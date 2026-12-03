"""HTTP transport of the worker: the API's worker gateway in PostgreSQL-only mode
(docs/portaldocs/37-worker-gateway.md).

The worker talks to the API alone, with an API key. No broker client and no Redis connection is
made: jobs are leased with long polls, cancellations are asked for with long polls, and status
updates, logs, heartbeats and registrations are posted.
"""

from __future__ import annotations

import asyncio
import contextlib
import json
import logging
import time
from dataclasses import dataclass
from typing import TYPE_CHECKING, Any, cast

from .gateway import (
    MAX_LOGS_PER_REQUEST,
    SETTLE_ACK,
    SETTLE_DEAD_LETTER,
    SETTLE_REQUEUE,
    SETTLE_RETRY,
    GatewayClient,
    GatewayError,
    ResolvedHttp,
    get_property,
    is_transient,
)
from .errors import AbortReason
from .processor import Delivery, RetryRequest, parse_job, parse_retry_count
from .protocol import DEAD_LETTER_ROUTING_KEY, EXCHANGE_DEAD_LETTER, QUEUE_WORKER_HEARTBEAT, QUEUE_WORKER_LOGS, Status

if TYPE_CHECKING:
    from .worker import Worker

MAX_JOBS_PER_REQUEST = 20
MAX_RENEW_PER_REQUEST = 500
MAX_CANCELLATION_IDS = 1000


@dataclass(eq=False)
class _Lease:
    """A job leased from the gateway."""

    id: int
    lease_id: str
    occurrence_id: str
    retry_count: int
    redelivered: bool
    body: bytes
    settled: bool = False
    """The gateway has been told the outcome (or was tried); nothing renews the lease any more."""
    lost: bool = False
    """The gateway said the lease is not held any more; the job is delivered again."""


@dataclass
class _Source:
    """Stands in for the RabbitMQ consumer the processor names in its logs."""

    queue: str


class HttpTransport:
    """Runs a worker on the API's worker gateway. One lease loop asks for as many jobs as the
    instance has free slots, leaving out job types at their own limit; leases are renewed every
    third of their lifetime while the jobs run, and every outcome is settled with the gateway.
    It is also the worker's publisher."""

    error_delay: float = 5
    """Wait after a failed lease or cancellation request."""
    min_poll_time: float = 1
    """An empty answer that came sooner than this is followed by a pause (the API answers at once while it stops)."""
    renewal_step: float = 0.25
    cancellation_wait: int = 20

    def __init__(self, worker: Worker) -> None:
        cfg = worker.options.http_resolved
        assert cfg is not None
        self.w = worker
        self.cfg: ResolvedHttp = cfg
        self.logger: logging.Logger = worker.logger
        self.client = GatewayClient(cfg, worker.worker_id, worker.logger, worker.instance_id)
        self._lease_seconds: float = 60
        self._held: dict[int, _Lease] = {}
        self._running = 0
        self._per_type: dict[str, int] = {}
        self._slot_freed = asyncio.Event()
        self._stopping = False
        self._lease_task: asyncio.Task[None] | None = None
        self._renew_task: asyncio.Task[None] | None = None
        self._cancel_task: asyncio.Task[None] | None = None
        self._tasks: set[asyncio.Task[Any]] = set()
        self._heartbeat_failed = False

    # Lifecycle

    async def start(self) -> None:
        """Registers the instance (repeated until ``startup_timeout`` while the API cannot be
        reached) and starts leasing jobs and listening for cancellations."""
        loop = asyncio.get_running_loop()
        deadline = loop.time() + self.w.options.startup_timeout

        while True:
            try:
                await self.w._register()
                break
            except Exception as error:  # noqa: BLE001
                if not is_transient(error):
                    raise ConnectionError(f"The worker gateway at {self.cfg.base_url} refused to register the worker: {error}") from error

                self.logger.warning("Could not reach the worker gateway at %s: %s", self.cfg.base_url, error)

                if loop.time() + 2 > deadline:
                    raise ConnectionError(f"Could not reach the worker gateway within {self.w.options.startup_timeout}s: {error}") from error

                await asyncio.sleep(2)

        self._lease_task = loop.create_task(self._lease_loop())
        self._renew_task = loop.create_task(self._renew_loop())
        self._cancel_task = loop.create_task(self._cancellation_loop())

        self.logger.info("Leasing jobs from %s over HTTP (max parallel jobs %d).", self.cfg.base_url, self.w.options.max_parallel_jobs)

    async def stop_consuming(self) -> None:
        """Stops leasing. Running jobs carry on and can still settle and report."""
        self._stopping = True
        await _cancel(self._lease_task)
        self._lease_task = None

    async def drained(self) -> None:
        """Runs once running jobs have finished or have been given back."""
        await _cancel(self._renew_task)
        await _cancel(self._cancel_task)
        self._renew_task = self._cancel_task = None

    async def close(self) -> None:
        """Disconnects after the final heartbeat and logs have been sent."""
        self._stopping = True

        for task in (self._lease_task, self._renew_task, self._cancel_task):
            await _cancel(task)

        self._lease_task = self._renew_task = self._cancel_task = None
        await self.client.close()

    # Publishing

    async def publish(self, exchange: str, routing_key: str, body: bytes, *, persistent: bool = True,
                      correlation_id: str | None = None, headers: dict[str, Any] | None = None, key: str | None = None) -> None:
        """Maps the processor's RabbitMQ-named destinations to the gateway's endpoints. A dead
        letter settles the job's lease."""
        if exchange == EXCHANGE_DEAD_LETTER and routing_key == DEAD_LETTER_ROUTING_KEY:
            await self._dead_letter(body, correlation_id, headers or {})
            return

        if exchange != "":
            raise ValueError(f"No gateway endpoint for exchange {exchange!r} and routing key {routing_key!r}")

        if routing_key == QUEUE_WORKER_LOGS:
            await self._send_logs(body)
            return

        heartbeat = routing_key == QUEUE_WORKER_HEARTBEAT

        try:
            await self.client.publish(routing_key, body)
        except Exception:
            if heartbeat:
                self._heartbeat_failed = True

            raise

        if heartbeat and self._heartbeat_failed:
            # The API may have dropped the instance while it could not be reached.
            self._heartbeat_failed = False
            self._spawn(self._register_again())

    async def _send_logs(self, body: bytes) -> None:
        batch = json.loads(body)
        logs = batch.get("logs") or []

        if len(logs) <= MAX_LOGS_PER_REQUEST:
            await self.client.publish(QUEUE_WORKER_LOGS, body)
            return

        for start in range(0, len(logs), MAX_LOGS_PER_REQUEST):
            part = logs[start:start + MAX_LOGS_PER_REQUEST]
            await self.client.publish(QUEUE_WORKER_LOGS, json.dumps({**batch, "logs": part, "count": len(part)}, default=str).encode())

    async def _register_again(self) -> None:
        try:
            await self.w._register()
        except Exception as error:  # noqa: BLE001
            self.logger.warning("Could not register again with the worker gateway: %s", error)
            self._heartbeat_failed = True

    # Leasing

    async def _lease_loop(self) -> None:
        loop = asyncio.get_running_loop()

        while not self._stopping:
            free = self.w.options.max_parallel_jobs - self._running

            if free <= 0:
                self._slot_freed.clear()
                await self._slot_freed.wait()
                continue

            excluded = [job.name for name, job in self.w._jobs.items() if self._per_type.get(name, 0) >= job.max_parallel_jobs]
            started = loop.time()

            try:
                response = await self.client.lease(min(free, MAX_JOBS_PER_REQUEST), excluded)
            except asyncio.CancelledError:
                raise
            except Exception as error:  # noqa: BLE001
                self.logger.warning("Could not lease jobs. Trying again in %ss: %s", _seconds(self.error_delay), error)

                if isinstance(error, GatewayError) and error.status == 403:
                    self._spawn(self._register_again())

                await asyncio.sleep(self.error_delay)
                continue

            lease_seconds = get_property(response, "leaseSeconds")

            if isinstance(lease_seconds, (int, float)) and lease_seconds > 0:
                self._lease_seconds = float(lease_seconds)

            jobs = get_property(response, "jobs") or []

            for job in jobs:
                if isinstance(job, dict):
                    self._start(job)

            if not jobs and loop.time() - started < self.min_poll_time:
                await asyncio.sleep(self.min_poll_time)

    def _start(self, job: dict[str, Any]) -> None:
        message_id = int(get_property(job, "id") or 0)
        lease_id = str(get_property(job, "leaseId") or "")
        running = self._held.get(message_id)

        # A lease that expired while its job still runs here (the API or its database was away for longer than a
        # lease) is handed out again, usually to this same instance. Starting it beside the running attempt ran the
        # body twice at once. The running attempt takes over the new lease instead, renews it and settles with it.
        # Its slot was never taken: the lease loop counts running jobs only.
        if running is not None and not running.settled:
            running.lease_id = lease_id
            running.lost = False
            self.logger.warning("Job message %s (occurrence %s) was delivered again while it still runs here. "
                                "Keeping the running attempt under the new lease.", message_id, running.occurrence_id)
            return

        body = get_property(job, "body")
        lease = _Lease(
            id=message_id,
            lease_id=lease_id,
            occurrence_id=str(get_property(job, "occurrenceId") or ""),
            retry_count=int(get_property(job, "retryCount") or 0),
            redelivered=bool(get_property(job, "redelivered")),
            body=body.encode() if isinstance(body, str) else b"",
        )

        self._held[lease.id] = lease
        self._running += 1
        self._spawn(self._run(lease))

    async def _run(self, lease: _Lease) -> None:
        parsed = parse_job(lease.body)
        key = parsed["jobNameInWorker"].lower() if parsed is not None else None
        registered = self.w._jobs.get(key) if key else None
        counted = False

        try:
            processor = self.w._processor

            if processor is None:
                await self._settle(lease, SETTLE_REQUEUE)
                return

            if registered is not None and key is not None:
                if self._per_type.get(key, 0) >= registered.max_parallel_jobs:
                    # More jobs of one type arrived in one answer than may run. The next request leaves the type out.
                    await self._settle(lease, SETTLE_REQUEUE)
                    return

                self._per_type[key] = self._per_type.get(key, 0) + 1
                counted = True

            await processor.handle(self._delivery(lease), cast(Any, registered or _Source("worker-gateway")))
        except Exception:  # noqa: BLE001
            self.logger.exception("Job message %s failed.", lease.id)
        finally:
            if counted and key is not None:
                self._per_type[key] -= 1

            if self._held.get(lease.id) is lease:
                del self._held[lease.id]

            self._running -= 1
            self._slot_freed.set()

    def _delivery(self, lease: _Lease) -> Delivery:
        async def ack() -> None:
            await self._settle(lease, SETTLE_ACK)

        async def nack(requeue: bool) -> None:
            if requeue:
                await self._settle(lease, SETTLE_REQUEUE)
            else:
                await self._settle(lease, SETTLE_DEAD_LETTER, retryCount=lease.retry_count, exception="The worker rejected the message.")

        async def reject(reason: str) -> None:
            await self._settle(lease, SETTLE_DEAD_LETTER, retryCount=lease.retry_count, exception=f"The worker rejected the message: {reason}")

        async def schedule_retry(request: RetryRequest) -> None:
            # The API waits out the delay, so the job holds no slot here meanwhile.
            delay = max(0, round(request.not_before - time.time()))
            await self._settle(lease, SETTLE_RETRY, retryCount=request.retry_count, maxRetries=request.max_retries, delaySeconds=delay)

        return Delivery(
            body=lease.body,
            headers={"OccurrenceId": lease.occurrence_id, "x-retry-count": lease.retry_count},
            correlation_id=lease.occurrence_id,
            redelivered=lease.redelivered,
            ack=ack,
            nack=nack,
            reject=reject,
            schedule_retry=schedule_retry,
        )

    async def _dead_letter(self, body: bytes, correlation_id: str | None, headers: dict[str, Any]) -> None:
        """Settles the job as a dead letter. The API keeps the job data it has, so only the failure is sent."""
        occurrence_id = (correlation_id or "").lower()
        lease = next((x for x in self._held.values() if x.occurrence_id.lower() == occurrence_id and not x.settled), None)

        if lease is None:
            self.logger.warning("Occurrence %s could not be dead-lettered: its job is not leased any more.", correlation_id)
            return

        message = json.loads(body)
        status = message.get("status")

        await self._settle(lease, SETTLE_DEAD_LETTER,
                           retryCount=parse_retry_count(headers),
                           maxRetries=_int(headers.get("MaxRetries")),
                           exception=message.get("exception"),
                           status=int(status) if isinstance(status, int) else int(Status.FAILED))

    async def _settle(self, lease: _Lease, settlement: int, **fields: Any) -> None:
        if lease.settled:
            return

        request: dict[str, Any] = {
            "id": lease.id,
            "leaseId": lease.lease_id,
            "settlement": settlement,
            "retryCount": 0,
            "maxRetries": 0,
            "delaySeconds": 0,
            "exception": None,
            "status": int(Status.FAILED),
            **fields,
        }

        try:
            if not await self.client.settle(request):
                lease.lost = True
                self.logger.warning("Job message %s was settled after its lease had been lost. The API delivers it again.", lease.id)
        except Exception as error:  # noqa: BLE001
            self.logger.error("Could not settle job message %s (settlement %d). The API delivers it again when its lease expires: %s",
                              lease.id, settlement, error)
        finally:
            # Also after a failure: nothing renews the lease any more.
            lease.settled = True

    # Renewing

    async def _renew_loop(self) -> None:
        loop = asyncio.get_running_loop()
        last = loop.time()

        while True:
            # Short steps: the lease time is only known from the first answer on.
            await asyncio.sleep(self.renewal_step)
            held = [x for x in self._held.values() if not x.settled and not x.lost]

            if not held:
                last = loop.time()
                continue

            if loop.time() - last < self._lease_seconds / 3:
                continue

            last = loop.time()

            for start in range(0, len(held), MAX_RENEW_PER_REQUEST):
                await self._renew(held[start:start + MAX_RENEW_PER_REQUEST])

    async def _renew(self, leases: list[_Lease]) -> None:
        # The lease ids as sent: a lease taken over meanwhile (a redelivery of a running job) must not be judged by this answer.
        sent = [(x, x.lease_id) for x in leases]

        try:
            result = await self.client.renew([{"id": x.id, "leaseId": lease_id} for x, lease_id in sent])
        except asyncio.CancelledError:
            raise
        except GatewayError as error:
            if error.status != 409:
                self.logger.warning("Could not renew the leases of running jobs: %s", error)
                return

            if len(leases) == 1:
                leases[0].lost = True
                self.logger.warning("Lost the lease of job message %s. The API delivers it again.", leases[0].id)
                return

            for lease in leases:
                await self._renew([lease])

            return
        except Exception as error:  # noqa: BLE001
            self.logger.warning("Could not renew the leases of running jobs: %s", error)
            return

        if result.lost:
            lost = set(result.lost)

            for lease, lease_id in sent:
                if lease.id in lost:
                    self._lose(lease, lease_id)
        elif result.renewed < sum(1 for x in leases if not x.settled and self._held.get(x.id) is x):
            self.logger.warning("Lost the lease of a running job. The API delivers it again.")

    def _lose(self, lease: _Lease, lease_id: str) -> None:
        """The gateway gave the lease to another instance, which may run the job now: stop this run. Nothing renews,
        settles or reports it any more; the API would refuse that from this instance."""
        if lease.settled or self._held.get(lease.id) is not lease or lease.lease_id != lease_id:
            return

        lease.settled = True
        lease.lost = True
        self.logger.warning("Lost the lease of job message %s (occurrence %s) to another instance. Cancelling its run.", lease.id, lease.occurrence_id)
        self.w._cancellations.abort(lease.occurrence_id, AbortReason.LEASE_LOST, "Another worker instance took over the lease of the job.")

    # Cancellations

    async def _cancellation_loop(self) -> None:
        loop = asyncio.get_running_loop()
        registry = self.w._cancellations

        while True:
            started = loop.time()

            try:
                cancelled = await self.client.cancellations(registry.running_ids()[:MAX_CANCELLATION_IDS], self.cancellation_wait)
            except asyncio.CancelledError:
                raise
            except Exception as error:  # noqa: BLE001
                self.logger.warning("Could not ask for cancellations. Trying again in %ss: %s", _seconds(self.error_delay), error)
                await asyncio.sleep(self.error_delay)
                continue

            stopped = 0

            for occurrence_id in cancelled:
                if registry.cancel(occurrence_id):
                    stopped += 1
                    self.logger.info("Cancelling occurrence %s.", occurrence_id)

            if stopped == 0 and loop.time() - started < self.min_poll_time:
                await asyncio.sleep(self.min_poll_time)

    def _spawn(self, coroutine: Any) -> None:
        task = asyncio.get_running_loop().create_task(coroutine)
        self._tasks.add(task)
        task.add_done_callback(self._tasks.discard)


async def _cancel(task: asyncio.Task[Any] | None) -> None:
    if task is None or task.done():
        return

    task.cancel()

    with contextlib.suppress(asyncio.CancelledError, Exception):
        await task


def _int(value: Any) -> int:
    if isinstance(value, bool):
        return 0

    if isinstance(value, int):
        return max(0, value)

    if isinstance(value, str) and value.strip().isdigit():
        return int(value)

    return 0



def _seconds(value: float) -> str:
    return str(int(value)) if float(value).is_integer() else str(value)
