"""A RabbitMQ worker registers again when the scheduler has forgotten it (its keys in Redis are gone)."""

from __future__ import annotations

import asyncio
import json
import logging
from typing import Any

import pytest

from milvaion import Worker

WORKER_KEY = "Milvaion:JobScheduler:workers:py-worker"
INSTANCE_KEY = "Milvaion:JobScheduler:workers:py-worker:instances:py-worker-abcd1234"


class FakePublisher:
    def __init__(self) -> None:
        self.messages: list[tuple[str, dict[str, Any]]] = []

    async def publish(self, exchange: str, routing_key: str, body: bytes, **kwargs: Any) -> None:
        self.messages.append((routing_key, json.loads(body)))

    def registrations(self) -> list[dict[str, Any]]:
        return [body for queue, body in self.messages if queue == "worker_registration_queue"]


class FakeRedis:
    """Stands in for the key-existence check against Redis."""

    def __init__(self, keys: set[str] | None = None, connected: bool = True) -> None:
        self.keys = set(keys if keys is not None else {WORKER_KEY, INSTANCE_KEY})
        self.connected = connected
        self.checks: list[list[str]] = []

    async def __call__(self, keys: list[str]) -> bool | None:
        self.checks.append(keys)

        if not self.connected:
            return None

        return all(key in self.keys for key in keys)


def make_worker(redis: FakeRedis | None, **options: Any) -> tuple[Worker, FakePublisher]:
    settings: dict[str, Any] = {"worker_id": "py-worker", "instance_id": "py-worker-abcd1234", "heartbeat_interval": 30,
                                "logger": logging.getLogger("milvaion-test"), **options}
    worker = Worker(**settings)
    worker.add_job("TestJob", lambda ctx: None)
    publisher = FakePublisher()
    worker._publisher = publisher
    worker._state = "running"

    if redis is not None:
        worker._worker_keys_exist = redis  # type: ignore[method-assign]

    return worker, publisher


def overdue(worker: Worker) -> None:
    """Moves the last check back past the check interval."""
    worker._last_forgotten_check = asyncio.get_running_loop().time() - 31


async def test_known_instance_is_not_registered_again() -> None:
    redis = FakeRedis()
    worker, publisher = make_worker(redis)
    overdue(worker)

    await worker._register_again_if_forgotten()

    assert redis.checks == [[WORKER_KEY, INSTANCE_KEY]]
    assert publisher.registrations() == []


@pytest.mark.parametrize("missing", [WORKER_KEY, INSTANCE_KEY])
async def test_forgotten_instance_registers_again(missing: str, caplog: pytest.LogCaptureFixture) -> None:
    # A heartbeat recreates the instance key but not the worker key, so both are checked.
    redis = FakeRedis({WORKER_KEY, INSTANCE_KEY} - {missing})
    worker, publisher = make_worker(redis)
    overdue(worker)

    with caplog.at_level(logging.WARNING, logger="milvaion-test"):
        await worker._register_again_if_forgotten()

    [registration] = publisher.registrations()
    assert registration == worker._build_registration() | {"ipAddress": registration["ipAddress"]}
    assert any("Registering again" in r.getMessage() for r in caplog.records)


async def test_check_runs_at_most_once_per_interval() -> None:
    redis = FakeRedis(set())
    worker, publisher = make_worker(redis, heartbeat_interval=5)

    # The first check waits one interval after start (at least 10 seconds).
    worker._last_forgotten_check = asyncio.get_running_loop().time() - 9
    await worker._register_again_if_forgotten()
    assert redis.checks == []

    worker._last_forgotten_check = asyncio.get_running_loop().time() - 10.5
    await worker._register_again_if_forgotten()
    await worker._register_again_if_forgotten()

    assert len(redis.checks) == 1
    assert len(publisher.registrations()) == 1


async def test_redis_not_connected_is_skipped_silently() -> None:
    redis = FakeRedis(set(), connected=False)
    worker, publisher = make_worker(redis)
    overdue(worker)

    await worker._register_again_if_forgotten()

    assert publisher.registrations() == []


async def test_redis_disabled_skips_the_check() -> None:
    redis = FakeRedis(set())
    worker, publisher = make_worker(redis, redis_url=None)
    overdue(worker)

    await worker._register_again_if_forgotten()

    assert redis.checks == []
    assert publisher.registrations() == []


@pytest.mark.parametrize("transport", ["kafka", "http"])
async def test_only_the_rabbitmq_transport_checks(transport: str) -> None:
    from milvaion import HttpOptions, KafkaOptions

    redis = FakeRedis(set())
    extra: dict[str, Any] = {"kafka": KafkaOptions(brokers="localhost:9092")} if transport == "kafka" else \
        {"http": HttpOptions(base_url="http://localhost:5000", api_key="k")}
    worker, publisher = make_worker(redis, transport=transport, **extra)
    overdue(worker)

    await worker._register_again_if_forgotten()

    assert redis.checks == []
    assert publisher.registrations() == []


async def test_heartbeat_loop_checks_after_sending_heartbeats(monkeypatch: pytest.MonkeyPatch) -> None:
    redis = FakeRedis(set())
    worker, publisher = make_worker(redis, heartbeat_interval=0.01)
    calls: list[str] = []
    original = worker._register_again_if_forgotten

    async def check() -> None:
        calls.append("check")
        await original()

    worker._register_again_if_forgotten = check  # type: ignore[method-assign]
    task = asyncio.get_running_loop().create_task(worker._heartbeat_loop())

    try:
        await asyncio.sleep(0)
        # The loop started its clock; the first check is still one interval (at least 10 s) away.
        assert worker._last_forgotten_check is not None
        await asyncio.sleep(0.05)
        assert calls and publisher.registrations() == []
        overdue(worker)

        for _ in range(100):
            if publisher.registrations():
                break
            await asyncio.sleep(0.01)
    finally:
        task.cancel()

    assert calls
    assert publisher.messages[0][0] == "worker_heartbeat_queue"
    assert len(publisher.registrations()) == 1
