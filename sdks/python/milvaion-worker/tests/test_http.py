"""Tests of the "http" transport against an in-process fake of the API's worker gateway."""

from __future__ import annotations

import asyncio
import json
import logging
import threading
import time
from collections.abc import Callable
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from typing import Any
from urllib.parse import parse_qs, urlsplit

import pytest

from milvaion import HttpOptions, JobContext, PermanentJobError, Worker, WorkerOptions
from milvaion.gateway import GatewayClient, GatewayError, http_options_from_env, resolve_http
from milvaion.http_transport import HttpTransport

API_KEY = "test-key-123"
JOB_ID = "0193a6c2-0000-7c41-9a3b-2f6e8d4c1b99"
OCCURRENCE_1 = "0193a6c2-5d1e-7c41-9a3b-2f6e8d4c1b01"
OCCURRENCE_2 = "0193a6c2-5d1e-7c41-9a3b-2f6e8d4c1b02"
PREFIX = "/base/api/v1/worker-gateway/"


class FakeGateway:
    """A local HTTP server that answers like the worker gateway and records every request."""

    def __init__(self) -> None:
        self.requests: list[dict[str, Any]] = []
        self.jobs: list[dict[str, Any]] = []
        self.cancelled: set[str] = set()
        self.settle_status: int | None = None
        self.lease_seconds = 30
        self.renew_hook: Callable[[dict[str, Any]], list[int]] | None = None
        """Given a renew request, returns the message ids to answer as lost."""
        self.lock = threading.Lock()
        self._next_id = 1
        fake = self

        class Handler(BaseHTTPRequestHandler):
            protocol_version = "HTTP/1.1"

            def log_message(self, *args: Any) -> None:
                pass

            def do_GET(self) -> None:
                self._handle("GET")

            def do_POST(self) -> None:
                self._handle("POST")

            def _handle(self, method: str) -> None:
                length = int(self.headers.get("Content-Length") or 0)
                raw = self.rfile.read(length) if length else b""
                url = urlsplit(self.path)
                status, answer = fake.answer(method, url.path, parse_qs(url.query), dict(self.headers), json.loads(raw) if raw else None)
                content = json.dumps(answer).encode()
                self.send_response(status)
                self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", str(len(content)))
                self.end_headers()
                self.wfile.write(content)

        self.server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.server.daemon_threads = True
        self.thread = threading.Thread(target=self.server.serve_forever, daemon=True)
        self.thread.start()

    @property
    def base_url(self) -> str:
        return f"http://127.0.0.1:{self.server.server_address[1]}/base"

    def close(self) -> None:
        self.server.shutdown()
        self.server.server_close()

    def add_job(self, occurrence_id: str, job_name: str = "SdkHttpJob", retry_count: int = 0, **job: Any) -> int:
        with self.lock:
            message_id = self._next_id
            self._next_id += 1
            body = {"id": JOB_ID, "displayName": "Test", "jobNameInWorker": job_name, "jobData": None, **job}
            self.jobs.append({"id": message_id, "leaseId": f"00000000-0000-0000-0000-{message_id:012d}", "occurrenceId": occurrence_id,
                              "retryCount": retry_count, "redelivered": False, "body": json.dumps(body)})
            return message_id

    def redeliver(self, message_id: int, lease_id: str, occurrence_id: str, job_name: str = "SdkHttpJob") -> None:
        """Hands a message out again under a new lease, as the API does once the old lease expired."""
        with self.lock:
            body = {"id": JOB_ID, "displayName": "Test", "jobNameInWorker": job_name, "jobData": None}
            self.jobs.append({"id": message_id, "leaseId": lease_id, "occurrenceId": occurrence_id,
                              "retryCount": 0, "redelivered": True, "body": json.dumps(body)})

    def answer(self, method: str, path: str, query: dict[str, list[str]], headers: dict[str, str], body: Any) -> tuple[int, Any]:
        endpoint = path[len(PREFIX):] if path.startswith(PREFIX) else path

        with self.lock:
            self.requests.append({"method": method, "endpoint": endpoint, "query": query, "headers": headers, "body": body})

        if headers.get("X-ApiKey") != API_KEY:
            return 401, {"message": "bad key"}

        if endpoint == "lease":
            deadline = time.monotonic() + min(0.3, body["waitSeconds"])

            while True:
                with self.lock:
                    excluded = {t.lower() for t in body.get("excludedJobTypes") or []}
                    take = [j for j in self.jobs if json.loads(j["body"])["jobNameInWorker"].lower() not in excluded][:body["maxJobs"]]

                    for job in take:
                        self.jobs.remove(job)

                if take or time.monotonic() >= deadline:
                    return 200, {"leaseSeconds": self.lease_seconds, "jobs": take}

                time.sleep(0.02)

        if endpoint == "cancellations":
            deadline = time.monotonic() + min(0.3, body["waitSeconds"])

            while True:
                with self.lock:
                    found = [i for i in body["occurrenceIds"] if i.lower() in self.cancelled]

                if found or time.monotonic() >= deadline:
                    return 200, {"occurrenceIds": found}

                time.sleep(0.02)

        if endpoint == "settle" and self.settle_status is not None:
            return self.settle_status, {"message": "The lease is not held."}

        if endpoint == "renew":
            lost = self.renew_hook(body) if self.renew_hook is not None else []
            return 200, {"renewed": len(body["leases"]) - len(lost), "lost": lost}

        return 200, {"accepted": 1}

    def to(self, endpoint: str) -> list[dict[str, Any]]:
        with self.lock:
            return [r for r in self.requests if r["endpoint"] == endpoint]

    def settles(self) -> list[dict[str, Any]]:
        return [r["body"] for r in self.to("settle")]

    def statuses(self, occurrence_id: str) -> list[int]:
        return [r["body"]["status"] for r in self.to("status") if r["body"]["occurrenceId"] == occurrence_id]


@pytest.fixture
def gateway() -> Any:
    fake = FakeGateway()
    yield fake
    fake.close()


@pytest.fixture(autouse=True)
def fast_loops(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setattr(HttpTransport, "min_poll_time", 0.05)
    monkeypatch.setattr(HttpTransport, "error_delay", 0.1)
    monkeypatch.setattr(HttpTransport, "renewal_step", 0.05)
    monkeypatch.setattr(HttpTransport, "cancellation_wait", 1)


def make_worker(gateway: FakeGateway, **options: Any) -> Worker:
    settings: dict[str, Any] = {
        "worker_id": "py-http-worker",
        "transport": "http",
        "http": HttpOptions(base_url=gateway.base_url, api_key=API_KEY, lease_wait=1, request_timeout=5),
        "job_heartbeat_interval": 0,
        "startup_timeout": 5,
        "shutdown_timeout": 2,
        "logger": logging.getLogger("milvaion-http-test"),
        **options,
    }
    return Worker(WorkerOptions(**settings))


async def wait_for(predicate: Callable[[], bool], timeout: float = 5) -> None:
    deadline = time.monotonic() + timeout

    while not predicate():
        if time.monotonic() > deadline:
            raise AssertionError("condition not met in time")

        await asyncio.sleep(0.02)


async def test_job_is_leased_processed_and_acked(gateway: FakeGateway) -> None:
    worker = make_worker(gateway)

    @worker.job("SdkHttpJob")
    async def run(ctx: JobContext) -> dict[str, Any]:
        ctx.log("hello from python")
        return {"ok": True, "language": "python"}

    message_id = gateway.add_job(OCCURRENCE_1)
    await worker.start()

    try:
        await wait_for(lambda: len(gateway.settles()) == 1)
        await wait_for(lambda: 2 in gateway.statuses(OCCURRENCE_1))
    finally:
        await worker.stop()

    settle = gateway.settles()[0]
    assert settle["settlement"] == 0
    assert settle["id"] == message_id
    assert settle["leaseId"] == f"00000000-0000-0000-0000-{message_id:012d}"
    assert settle["workerId"] == "py-http-worker"

    assert gateway.statuses(OCCURRENCE_1)[0] == 1
    completed = [r["body"] for r in gateway.to("status") if r["body"]["status"] == 2][0]
    assert json.loads(completed["result"]) == {"ok": True, "language": "python"}

    registration = gateway.to("register")[0]["body"]
    assert registration["workerId"] == "py-http-worker"
    assert registration["jobTypes"] == ["SdkHttpJob"]

    logs = [entry["log"]["message"] for r in gateway.to("logs") for entry in r["body"]["logs"]]
    assert "hello from python" in logs
    assert all(r["query"] == {"workerId": ["py-http-worker"]} for r in gateway.to("logs"))

    lease = gateway.to("lease")[0]["body"]
    assert lease["workerId"] == "py-http-worker"
    assert lease["instanceId"] == worker.instance_id and lease["instanceId"].startswith("py-http-worker-")
    assert lease["waitSeconds"] == 1
    assert 1 <= lease["maxJobs"] <= 20

    # The final heartbeat says the instance is leaving.
    assert gateway.to("heartbeat")[-1]["body"]["isStopping"] is True


async def test_api_key_header_is_sent_on_every_request(gateway: FakeGateway) -> None:
    worker = make_worker(gateway)
    worker.add_job("SdkHttpJob", lambda ctx: None)
    gateway.add_job(OCCURRENCE_1)
    await worker.start()

    try:
        await wait_for(lambda: len(gateway.settles()) == 1 and len(gateway.to("cancellations")) >= 1)
    finally:
        await worker.stop()

    endpoints = {r["endpoint"] for r in gateway.requests}
    assert {"register", "heartbeat", "lease", "status", "settle", "cancellations"} <= endpoints
    assert all(r["headers"].get("X-ApiKey") == API_KEY for r in gateway.requests)


async def test_failing_job_is_settled_as_retry_with_backoff(gateway: FakeGateway) -> None:
    worker = make_worker(gateway)

    @worker.job("SdkHttpJob", max_retries=3, base_retry_delay=3)
    async def run(ctx: JobContext) -> None:
        raise RuntimeError("boom")

    gateway.add_job(OCCURRENCE_1, retry_count=1)
    await worker.start()

    try:
        await wait_for(lambda: len(gateway.settles()) == 1)
    finally:
        await worker.stop()

    settle = gateway.settles()[0]
    assert settle["settlement"] == 2
    assert settle["retryCount"] == 2
    assert settle["maxRetries"] == 3
    assert settle["delaySeconds"] == 6  # 3 * 2^1


async def test_last_retry_is_dead_lettered(gateway: FakeGateway) -> None:
    worker = make_worker(gateway)

    @worker.job("SdkHttpJob", max_retries=2, base_retry_delay=1)
    async def run(ctx: JobContext) -> None:
        raise RuntimeError("still failing")

    gateway.add_job(OCCURRENCE_1, retry_count=2)
    await worker.start()

    try:
        await wait_for(lambda: len(gateway.settles()) == 1)
    finally:
        await worker.stop()

    settle = gateway.settles()[0]
    assert settle["settlement"] == 3
    assert settle["retryCount"] == 2
    assert settle["maxRetries"] == 2
    assert settle["status"] == 3
    assert "Max retries (2) exceeded" in settle["exception"]


async def test_permanent_error_is_dead_lettered(gateway: FakeGateway) -> None:
    worker = make_worker(gateway)

    @worker.job("SdkHttpJob", max_retries=5)
    async def run(ctx: JobContext) -> None:
        raise PermanentJobError("bad input")

    gateway.add_job(OCCURRENCE_1)
    await worker.start()

    try:
        await wait_for(lambda: len(gateway.settles()) == 1)
    finally:
        await worker.stop()

    settle = gateway.settles()[0]
    assert settle["settlement"] == 3
    assert settle["maxRetries"] == 0
    assert settle["exception"].startswith("[PERMANENT FAILURE]")
    assert "bad input" in settle["exception"]
    assert 3 in gateway.statuses(OCCURRENCE_1)


async def test_unknown_job_type_is_dead_lettered(gateway: FakeGateway) -> None:
    worker = make_worker(gateway)
    worker.add_job("SdkHttpJob", lambda ctx: None)
    gateway.add_job(OCCURRENCE_1, job_name="OtherJob")
    await worker.start()

    try:
        await wait_for(lambda: len(gateway.settles()) == 1)
    finally:
        await worker.stop()

    assert gateway.settles()[0]["settlement"] == 3


async def test_conflict_on_settle_does_not_crash_the_worker(gateway: FakeGateway) -> None:
    worker = make_worker(gateway)
    done: list[str] = []

    @worker.job("SdkHttpJob")
    async def run(ctx: JobContext) -> None:
        done.append(ctx.occurrence_id)

    gateway.settle_status = 409
    gateway.add_job(OCCURRENCE_1)
    await worker.start()

    try:
        await wait_for(lambda: len(gateway.settles()) == 1)
        # Still leasing: the next job runs and settles.
        gateway.settle_status = None
        gateway.add_job(OCCURRENCE_2)
        await wait_for(lambda: len(gateway.settles()) == 2)
        assert worker._state == "running"
    finally:
        await worker.stop()

    assert done == [OCCURRENCE_1, OCCURRENCE_2]
    # A 409 is not retried: the lease is gone.
    assert [s["settlement"] for s in gateway.settles()] == [0, 0]


async def test_cancellation_stops_a_running_job(gateway: FakeGateway) -> None:
    worker = make_worker(gateway)
    started = asyncio.Event()

    @worker.job("SdkHttpJob")
    async def run(ctx: JobContext) -> None:
        started.set()
        await asyncio.sleep(30)

    gateway.add_job(OCCURRENCE_1)
    await worker.start()

    try:
        await asyncio.wait_for(started.wait(), 5)
        gateway.cancelled.add(OCCURRENCE_1)
        await wait_for(lambda: len(gateway.settles()) == 1)
    finally:
        await worker.stop()

    assert 4 in gateway.statuses(OCCURRENCE_1)
    assert gateway.settles()[0]["settlement"] == 0
    assert any(OCCURRENCE_1 in r["body"]["occurrenceIds"] for r in gateway.to("cancellations"))


async def test_leases_are_renewed_while_a_job_runs(gateway: FakeGateway) -> None:
    gateway.lease_seconds = 1
    worker = make_worker(gateway)
    release = asyncio.Event()

    @worker.job("SdkHttpJob")
    async def run(ctx: JobContext) -> None:
        await release.wait()

    message_id = gateway.add_job(OCCURRENCE_1)
    await worker.start()

    try:
        await wait_for(lambda: len(gateway.to("renew")) >= 2)
        release.set()
        await wait_for(lambda: len(gateway.settles()) == 1)
    finally:
        await worker.stop()

    leases = gateway.to("renew")[0]["body"]["leases"]
    assert leases == [{"id": message_id, "leaseId": f"00000000-0000-0000-0000-{message_id:012d}"}]


async def test_redelivery_of_a_job_still_running_here_keeps_the_running_attempt_under_the_new_lease(gateway: FakeGateway) -> None:
    worker = make_worker(gateway, max_parallel_jobs=2)
    started = asyncio.Event()
    release = asyncio.Event()
    runs: list[str] = []

    @worker.job("SdkHttpJob", max_parallel_jobs=2)
    async def run(ctx: JobContext) -> None:
        runs.append(ctx.occurrence_id)
        started.set()
        await release.wait()

    message_id = gateway.add_job(OCCURRENCE_1)
    new_lease = "00000000-0000-0000-0000-000000000099"
    await worker.start()

    try:
        await asyncio.wait_for(started.wait(), 5)
        gateway.redeliver(message_id, new_lease, OCCURRENCE_1)
        await wait_for(lambda: not gateway.jobs)
        # The slot taken for the second delivery is free again: the next lease asks for both slots.
        await wait_for(lambda: gateway.to("lease")[-1]["body"]["maxJobs"] == 1)
        await asyncio.sleep(0.1)
        release.set()
        await wait_for(lambda: len(gateway.settles()) == 1)
        await asyncio.sleep(0.1)
    finally:
        await worker.stop()

    assert runs == [OCCURRENCE_1]
    [settle] = gateway.settles()
    assert settle["settlement"] == 0
    assert settle["id"] == message_id
    assert settle["leaseId"] == new_lease


async def test_lost_lease_cancels_the_run_without_settling_it(gateway: FakeGateway) -> None:
    gateway.lease_seconds = 1
    worker = make_worker(gateway)
    started = asyncio.Event()
    cancelled = asyncio.Event()

    @worker.job("SdkHttpJob")
    async def run(ctx: JobContext) -> None:
        started.set()

        try:
            await asyncio.sleep(30)
        except asyncio.CancelledError:
            cancelled.set()
            raise

    message_id = gateway.add_job(OCCURRENCE_1)
    gateway.renew_hook = lambda body: [x["id"] for x in body["leases"] if x["id"] == message_id]
    await worker.start()

    try:
        await asyncio.wait_for(started.wait(), 5)
        await asyncio.wait_for(cancelled.wait(), 5)
        await wait_for(lambda: worker._http._running == 0)
        await asyncio.sleep(0.2)
        renews = len(gateway.to("renew"))
        await asyncio.sleep(0.5)
    finally:
        await worker.stop()

    # Nothing settles or reports the run: another instance holds its lease now.
    assert gateway.settles() == []
    assert gateway.statuses(OCCURRENCE_1) == [1]
    # And nothing renews it any more.
    assert len(gateway.to("renew")) == renews


async def test_lost_lease_that_was_replaced_meanwhile_does_not_cancel_the_run(gateway: FakeGateway) -> None:
    gateway.lease_seconds = 1
    worker = make_worker(gateway)
    started = asyncio.Event()
    release = asyncio.Event()
    aborted: list[bool] = []

    @worker.job("SdkHttpJob")
    async def run(ctx: JobContext) -> None:
        started.set()
        await release.wait()
        aborted.append(ctx.is_aborted)

    message_id = gateway.add_job(OCCURRENCE_1)
    old_lease = f"00000000-0000-0000-0000-{message_id:012d}"
    new_lease = "00000000-0000-0000-0000-000000000099"
    answered: list[bool] = []

    def renew_hook(body: dict[str, Any]) -> list[int]:
        if answered or not any(x["leaseId"] == old_lease for x in body["leases"]):
            return []

        # While this renew is in flight, the API hands the job out again under a new lease (fix B takes it over);
        # the late answer then says the old lease is lost.
        gateway.redeliver(message_id, new_lease, OCCURRENCE_1)
        deadline = time.monotonic() + 3

        while gateway.jobs and time.monotonic() < deadline:
            time.sleep(0.01)

        time.sleep(0.3)
        answered.append(True)
        return [message_id]

    gateway.renew_hook = renew_hook
    await worker.start()

    try:
        await asyncio.wait_for(started.wait(), 5)
        await wait_for(lambda: bool(answered))
        await asyncio.sleep(0.3)
        release.set()
        await wait_for(lambda: len(gateway.settles()) == 1)
    finally:
        await worker.stop()

    assert aborted == [False]
    [settle] = gateway.settles()
    assert settle["settlement"] == 0 and settle["leaseId"] == new_lease
    assert 2 in gateway.statuses(OCCURRENCE_1)


async def test_shutdown_requeues_a_job_that_cannot_finish(gateway: FakeGateway) -> None:
    worker = make_worker(gateway, shutdown_timeout=0.3)
    started = asyncio.Event()

    @worker.job("SdkHttpJob")
    async def run(ctx: JobContext) -> None:
        started.set()
        await asyncio.sleep(30)

    gateway.add_job(OCCURRENCE_1)
    await worker.start()
    await asyncio.wait_for(started.wait(), 5)
    await worker.stop()

    assert [s["settlement"] for s in gateway.settles()] == [1]


async def test_per_type_limit_is_sent_as_excluded_type(gateway: FakeGateway) -> None:
    worker = make_worker(gateway, max_parallel_jobs=4)
    release = asyncio.Event()

    @worker.job("SdkHttpJob", max_parallel_jobs=1)
    async def run(ctx: JobContext) -> None:
        await release.wait()

    gateway.add_job(OCCURRENCE_1)
    await worker.start()

    try:
        await wait_for(lambda: any(r["body"]["excludedJobTypes"] == ["SdkHttpJob"] for r in gateway.to("lease")))
        release.set()
        await wait_for(lambda: len(gateway.settles()) == 1)
    finally:
        await worker.stop()


async def test_no_redis_or_broker_connection_in_http_mode(gateway: FakeGateway, monkeypatch: pytest.MonkeyPatch) -> None:
    import aio_pika
    import redis.asyncio

    from milvaion import cancellation

    attempts: list[str] = []

    async def no_amqp(*args: Any, **kwargs: Any) -> Any:
        attempts.append("rabbitmq")
        raise AssertionError("RabbitMQ must not be used")

    def no_redis(*args: Any, **kwargs: Any) -> Any:
        attempts.append("redis")
        raise AssertionError("Redis must not be used")

    monkeypatch.setattr(aio_pika, "connect_robust", no_amqp)
    monkeypatch.setattr(redis.asyncio, "from_url", no_redis)
    monkeypatch.setattr(cancellation.aioredis, "from_url", no_redis)

    # redis_url keeps its default: the http transport ignores it.
    worker = make_worker(gateway)
    assert worker.options.redis_url
    worker.add_job("SdkHttpJob", lambda ctx: {"ok": True})
    gateway.add_job(OCCURRENCE_1)
    await worker.start()

    try:
        await wait_for(lambda: len(gateway.settles()) == 1)
    finally:
        await worker.stop()

    assert attempts == []
    assert worker._connection is None
    assert worker._listener is None


async def test_lease_errors_are_retried_and_do_not_end_the_worker(gateway: FakeGateway) -> None:
    worker = make_worker(gateway)
    worker.add_job("SdkHttpJob", lambda ctx: None)
    await worker.start()

    try:
        original = gateway.answer
        failures = {"count": 0}

        def flaky(method: str, path: str, query: Any, headers: Any, body: Any) -> tuple[int, Any]:
            if path.endswith("/lease") and failures["count"] < 3:
                failures["count"] += 1
                return 503, {"message": "unavailable"}

            return original(method, path, query, headers, body)

        gateway.answer = flaky  # type: ignore[method-assign]
        gateway.add_job(OCCURRENCE_1)
        await wait_for(lambda: len(gateway.settles()) == 1)
        assert failures["count"] == 3
    finally:
        await worker.stop()


async def test_start_fails_when_the_key_is_refused(gateway: FakeGateway) -> None:
    worker = make_worker(gateway, http=HttpOptions(base_url=gateway.base_url, api_key="wrong"))
    worker.add_job("SdkHttpJob", lambda ctx: None)

    with pytest.raises(ConnectionError, match="401"):
        await worker.start()

    assert worker._state == "stopped"


async def test_client_retries_transient_errors_and_keeps_connections(gateway: FakeGateway) -> None:
    client = GatewayClient(resolve_http(HttpOptions(base_url=gateway.base_url, api_key=API_KEY)), "py-http-worker", logging.getLogger("t"))
    client.retry_delay = 0.01
    original = gateway.answer
    failures = {"count": 0}

    def flaky(method: str, path: str, query: Any, headers: Any, body: Any) -> tuple[int, Any]:
        if path.endswith("/status") and failures["count"] < 2:
            failures["count"] += 1
            return 502, {}

        return original(method, path, query, headers, body)

    gateway.answer = flaky  # type: ignore[method-assign]

    try:
        await client.publish("job_status_updates_queue", json.dumps({"workerId": "py-http-worker", "status": 1}).encode())
        assert failures["count"] == 2

        with pytest.raises(GatewayError) as error:
            gateway.answer = lambda *a: (400, {"message": "bad request"})  # type: ignore[method-assign]
            await client.publish("job_status_updates_queue", b"{}")

        assert error.value.status == 400
        assert "bad request" in str(error.value)
        assert API_KEY not in str(error.value)
    finally:
        await client.close()


def test_http_options_validation() -> None:
    with pytest.raises(ValueError, match="base_url"):
        WorkerOptions(worker_id="w", transport="http", http=HttpOptions(base_url="ftp://x", api_key="k"))

    with pytest.raises(ValueError, match="api_key"):
        WorkerOptions(worker_id="w", transport="http", http=HttpOptions(base_url="http://localhost:5000"))

    options = WorkerOptions(worker_id="w", transport="HTTP", http=HttpOptions(base_url="https://api.example.com/milvaion/", api_key="secret-key",
                                                                              lease_wait=99))
    assert options.transport == "http"
    assert options.http_resolved is not None
    assert options.http_resolved.base_url == "https://api.example.com/milvaion"
    assert options.http_resolved.lease_wait == 30
    assert options.http_resolved.request_timeout == 30
    assert "secret-key" not in repr(options)
    assert "secret-key" not in repr(options.http_resolved)


def test_http_options_from_env(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setenv("MILVAION_WORKER_ID", "env-worker")
    monkeypatch.setenv("MILVAION_TRANSPORT", "http")
    monkeypatch.setenv("MILVAION_HTTP_BASE_URL", "http://localhost:5000")
    monkeypatch.setenv("MILVAION_BASE_URL", "http://ignored:1")
    monkeypatch.setenv("MILVAION_HTTP_API_KEY", "env-key")
    monkeypatch.setenv("MILVAION_HTTP_REQUEST_TIMEOUT_SECONDS", "10")
    monkeypatch.setenv("MILVAION_HTTP_LEASE_WAIT_SECONDS", "5")

    options = WorkerOptions.from_env()
    assert options.http_resolved is not None
    assert options.http_resolved.base_url == "http://localhost:5000"
    assert options.http_resolved.api_key == "env-key"
    assert options.http_resolved.request_timeout == 10
    assert options.http_resolved.lease_wait == 5

    assert http_options_from_env(lambda key: "").base_url is None
