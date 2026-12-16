from __future__ import annotations

import asyncio
import copy
import json
from datetime import datetime, timedelta, timezone
from typing import Any

import pytest

from milvaion import JobSuspended, Status
from milvaion.context import JobContext, _Abort
from milvaion.durable import KIND_EVENT, KIND_SLEEP, KIND_STEP, DurableRuntime, durable_job_body, parse_durable_state
from test_processor import JOB_ID, OCCURRENCE_ID, FakeDelivery, Harness

S = Status
HOUR = 3600


class OrderJob:
    """The job of the .NET tests: a step, a long sleep, an event wait and another step."""

    def __init__(self) -> None:
        self.charge_runs = 0
        self.ship_runs = 0
        self.charged: Any = None
        self.approval: Any = None

    async def handle(self, ctx: JobContext) -> None:
        def charge() -> int:
            self.charge_runs += 1
            return 42

        async def ship() -> None:
            self.ship_runs += 1

        self.charged = await ctx.step("charge", charge)
        await ctx.sleep(HOUR)
        self.approval = await ctx.wait_for_event("order.approved", timedelta(days=1), correlation="order-1")
        await ctx.step("ship", ship)


def updates(h: Harness) -> list[dict[str, Any]]:
    return [m["body"] for m in h.pub.to("job_status_updates_queue")]


def suspended(h: Harness) -> dict[str, Any]:
    found = [u for u in updates(h) if u["status"] == S.SUSPENDED]
    assert found, "the run suspended"
    return found[-1]


def resume_from(previous: dict[str, Any] | None, update: dict[str, Any], event_payload: str | None = None) -> tuple[dict[str, Any], dict[str, Any]]:
    """What the API does at suspendUntil or when the event arrives: merges the reported checkpoints, closes the open one and
    sends the stored job body again with ``durable``."""
    by_seq = {c["seq"]: c for c in (previous or {}).get("checkpoints", [])}

    for checkpoint in update["durable"]["checkpoints"]:
        by_seq[checkpoint["seq"]] = copy.deepcopy(checkpoint)

    for checkpoint in by_seq.values():
        if checkpoint["done"]:
            continue

        checkpoint["done"] = True
        checkpoint["doneAt"] = datetime.now(timezone.utc).isoformat()

        if checkpoint["kind"] == KIND_EVENT:
            checkpoint["timedOut"] = event_payload is None
            checkpoint["result"] = event_payload

    state = {"version": 1, "resume": (previous or {}).get("resume", 0) + 1, "checkpoints": sorted(by_seq.values(), key=lambda c: c["seq"])}

    return state, {**update["durable"]["job"], "durable": state}


async def run(job: Any, body: dict[str, Any] | None = None, *, redelivered: bool = False, **options: Any) -> tuple[Harness, FakeDelivery]:
    h = Harness({"TestJob": job.handle if isinstance(job, OrderJob) else job}, **options)
    d = FakeDelivery(body, redelivered=redelivered)
    await h.handle(d)
    return h, d


async def test_first_run_runs_the_step_once_and_suspends_at_a_long_sleep() -> None:
    job = OrderJob()
    h, d = await run(job)

    assert d.settled == ["ack"]
    assert h.pub.dead_lettered() == [], "a suspension is not dead-lettered"
    assert h.pub.to(h.consumer.queue) == [], "nor retried"
    assert job.charge_runs == 1
    assert h.processor.running == 0, "the slot is free"

    update = suspended(h)
    assert update["resume"] == 0
    assert update["durable"]["version"] == 1
    until = datetime.fromisoformat(update["durable"]["suspendUntil"].replace("Z", "+00:00"))
    assert abs((until - datetime.now(timezone.utc)).total_seconds() - HOUR) < 60
    assert "waitSeq" not in update["durable"]
    assert [(c["seq"], c["kind"], c["name"], c.get("result"), c["done"]) for c in update["durable"]["checkpoints"]] == [
        (0, KIND_STEP, "charge", "42", True), (1, KIND_SLEEP, "sleep", None, False)]


async def test_a_finished_step_is_reported_at_once_with_a_running_status() -> None:
    h, _ = await run(OrderJob())

    all_updates = updates(h)
    report = next(u for u in all_updates if u["status"] == S.RUNNING and "durable" in u)

    assert all_updates.index(report) < next(i for i, u in enumerate(all_updates) if u["status"] == S.SUSPENDED)
    assert [(c["name"], c["done"]) for c in report["durable"]["checkpoints"]] == [("charge", True)]


async def test_every_status_update_carries_resume() -> None:
    job = OrderJob()
    first, _ = await run(job, redelivered=True)

    assert len(updates(first)) >= 3
    assert all(u["resume"] == 0 for u in updates(first))

    _, body = resume_from(None, suspended(first))
    second, _ = await run(job, body)

    assert all(u["resume"] == 1 for u in updates(second))


async def test_resume_replays_finished_steps_and_suspends_at_the_event_wait() -> None:
    job = OrderJob()
    first, _ = await run(job)
    _, body = resume_from(None, suspended(first))

    second, d = await run(job, body)

    assert d.settled == ["ack"]
    assert job.charge_runs == 1, "the step's result is replayed, not run again"
    assert job.charged == 42

    update = suspended(second)
    assert update["resume"] == 1
    assert update["durable"]["waitSeq"] == 2
    waits = [c for c in update["durable"]["checkpoints"] if c["kind"] == KIND_EVENT]
    assert [(c["name"], c["correlation"], c["done"]) for c in waits] == [("order.approved", "order-1", False)]


async def test_the_event_resumes_with_its_payload_and_the_job_finishes() -> None:
    job = OrderJob()
    first, _ = await run(job)
    s1, b1 = resume_from(None, suspended(first))
    second, _ = await run(job, b1)
    _, b2 = resume_from(s1, suspended(second), '{"approvedBy":"ayse"}')

    third, _ = await run(job, b2)

    assert third.pub.statuses()[-1] == S.COMPLETED
    assert job.approval.received is True
    assert job.approval.payload == '{"approvedBy":"ayse"}'
    assert job.approval.data["approvedBy"] == "ayse"
    assert (job.charge_runs, job.ship_runs) == (1, 1)


async def test_a_timed_out_wait_resumes_without_the_event() -> None:
    job = OrderJob()
    first, _ = await run(job)
    s1, b1 = resume_from(None, suspended(first))
    second, _ = await run(job, b1)
    _, b2 = resume_from(s1, suspended(second), None)

    third, _ = await run(job, b2)

    assert third.pub.statuses()[-1] == S.COMPLETED
    assert job.approval.received is False
    assert job.approval.payload is None
    assert job.approval.data is None


async def test_a_passed_deadline_the_api_has_not_closed_times_out_in_the_worker() -> None:
    job = OrderJob()
    now = datetime.now(timezone.utc)
    durable = {"version": 1, "resume": 2, "checkpoints": [
        {"seq": 0, "kind": KIND_STEP, "name": "charge", "result": "42", "done": True},
        {"seq": 1, "kind": KIND_SLEEP, "name": "sleep", "until": (now - timedelta(hours=2)).isoformat(), "done": True},
        # .NET writes seven fractional digits.
        {"seq": 2, "kind": KIND_EVENT, "name": "order.approved", "correlation": "order-1", "until": (now - timedelta(seconds=1)).strftime("%Y-%m-%dT%H:%M:%S.%f0Z"), "done": False},
    ]}

    h, _ = await run(job, {"durable": durable})

    assert h.pub.statuses()[-1] == S.COMPLETED
    assert job.approval.received is False

    timed_out = next(u for u in updates(h) if u.get("durable") and u["durable"]["checkpoints"][0]["seq"] == 2)
    assert timed_out["status"] == S.RUNNING
    assert timed_out["durable"]["checkpoints"][0]["timedOut"] is True
    assert timed_out["durable"]["checkpoints"][0]["done"] is True


async def test_a_crash_after_a_step_does_not_run_the_step_again() -> None:
    # The worker died after it reported the charge step; the occurrence is sent again with that checkpoint.
    job = OrderJob()
    h, _ = await run(job, {"durable": {"version": 1, "resume": 1, "checkpoints": [{"seq": 0, "kind": KIND_STEP, "name": "charge", "result": "7", "done": True}]}})

    assert job.charge_runs == 0
    assert job.charged == 7
    assert suspended(h)["resume"] == 1


async def test_the_durable_state_is_read_case_insensitively() -> None:
    job = OrderJob()
    await run(job, {"Durable": {"Version": 1, "Resume": 1, "Checkpoints": [{"Seq": 0, "Kind": 0, "Name": "charge", "Result": "9", "Done": True}]}})

    assert (job.charge_runs, job.charged) == (0, 9)


async def test_changed_code_fails_permanently_with_a_clear_error() -> None:
    h, _ = await run(OrderJob(), {"durable": {"version": 1, "resume": 1, "checkpoints": [{"seq": 0, "kind": KIND_STEP, "name": "reserve", "result": "1", "done": True}]}})

    final = h.pub.last_status()
    assert final["status"] == S.FAILED
    assert final["exception"].startswith("[PERMANENT FAILURE] ")
    assert "does not match at position 0" in final["exception"]
    assert "step 'charge'" in final["exception"] and "step 'reserve'" in final["exception"]
    assert len(h.pub.dead_lettered()) == 1
    assert h.pub.to(h.consumer.queue) == [], "not retried"


async def test_a_recorded_result_that_cannot_be_read_fails_permanently() -> None:
    h, _ = await run(OrderJob(), {"durable": {"version": 1, "resume": 1, "checkpoints": [{"seq": 0, "kind": KIND_STEP, "name": "charge", "result": "{not json", "done": True}]}})

    assert h.pub.last_status()["status"] == S.FAILED
    assert h.pub.last_status()["exception"].startswith("[PERMANENT FAILURE] ")


async def test_a_newer_protocol_fails_permanently() -> None:
    h, _ = await run(OrderJob(), {"durable": {"version": 2, "resume": 1, "checkpoints": []}})

    final = h.pub.last_status()
    assert final["status"] == S.FAILED
    assert final["exception"].startswith("[PERMANENT FAILURE] ")
    assert "Upgrade the worker SDK" in final["exception"]
    assert final["resume"] == 1


async def test_a_swallowed_suspension_still_suspends() -> None:
    later: list[BaseException] = []

    async def job(ctx: JobContext) -> None:
        try:
            await ctx.sleep(300)
        except Exception:  # noqa: BLE001 - wrong, but common
            pass

        try:
            await ctx.step("after", lambda: 1)
        except Exception as error:  # noqa: BLE001
            later.append(error)

    h, _ = await run(job)

    assert isinstance(later[0], JobSuspended), "later durable calls suspend again"
    assert suspended(h)["durable"]["suspendUntil"]
    assert S.COMPLETED not in h.pub.statuses()


async def test_a_short_sleep_waits_in_the_worker() -> None:
    async def job(ctx: JobContext) -> None:
        await ctx.sleep(0.02)

    h, _ = await run(job)

    assert h.pub.statuses()[-1] == S.COMPLETED
    assert h.sleeps == [0.02]

    report = next(u for u in updates(h) if "durable" in u)
    assert report["status"] == S.RUNNING
    assert (report["durable"]["checkpoints"][0]["kind"], report["durable"]["checkpoints"][0]["done"]) == (KIND_SLEEP, True)


async def test_parallel_durable_calls_are_refused() -> None:
    async def job(ctx: JobContext) -> None:
        gate = asyncio.Event()

        async def slow() -> int:
            await gate.wait()
            return 1

        first = asyncio.ensure_future(ctx.step("a", slow))
        await asyncio.sleep(0)
        second = asyncio.ensure_future(ctx.step("b", lambda: 2))
        await asyncio.sleep(0)
        gate.set()
        await asyncio.gather(first, second)

    h, _ = await run(job, max_retries=0)

    final = h.pub.last_status()
    assert final["status"] == S.FAILED
    assert "must not run in parallel" in final["exception"]


async def test_a_duplicate_delivery_of_the_same_resume_replays_the_same_way() -> None:
    job = OrderJob()
    first, _ = await run(job)
    _, body = resume_from(None, suspended(first))

    a, _ = await run(job, body)
    b, _ = await run(job, body)

    assert suspended(a)["durable"]["waitSeq"] == suspended(b)["durable"]["waitSeq"]
    assert job.charge_runs == 1


async def test_the_job_body_goes_back_without_its_durable_property() -> None:
    h, _ = await run(OrderJob(), {"jobData": '{"x":1}', "Durable": {"version": 1, "resume": 1, "checkpoints": [
        {"seq": 0, "kind": 0, "name": "charge", "result": "1", "done": True}]}})

    job = suspended(h)["durable"]["job"]
    assert (job["id"], job["jobNameInWorker"], job["jobData"]) == (JOB_ID, "TestJob", '{"x":1}')
    assert "Durable" not in job and "durable" not in job


def test_durable_is_stripped_from_a_body_case_insensitively() -> None:
    body = b'{"id":"1","jobNameInWorker":"OrderJob","Durable":{"resume":1,"checkpoints":[]},"jobData":"{}"}'

    assert durable_job_body(body) == {"id": "1", "jobNameInWorker": "OrderJob", "jobData": "{}"}
    assert durable_job_body(b"not json") is None


def test_a_first_run_has_no_state() -> None:
    assert parse_durable_state({"id": "1"}) is None
    assert parse_durable_state({"durable": {}}) == {"version": 1, "resume": 0, "checkpoints": []}


async def test_a_step_result_larger_than_the_limit_is_refused() -> None:
    with pytest.raises(Exception, match="at most 262144"):
        await DurableRuntime(None).step("big", lambda: "x" * 262_144)


async def test_at_most_1000_durable_calls() -> None:
    runtime = DurableRuntime(None)

    for i in range(1000):
        await runtime.step("s", lambda i=i: i)

    with pytest.raises(Exception, match="at most 1000 durable calls"):
        await runtime.step("s", lambda: 0)


async def test_a_finished_step_is_published_right_away() -> None:
    published: list[dict[str, Any]] = []

    async def publish(checkpoint: dict[str, Any]) -> None:
        published.append(checkpoint)

    assert await DurableRuntime(None, publish=publish).step("a", lambda: "x") == "x"
    assert [(c["name"], c["result"], c["done"]) for c in published] == [("a", '"x"', True)]
    assert "until" not in published[0] and "correlation" not in published[0]


async def test_durable_calls_are_not_supported_outside_a_worker() -> None:
    ctx = JobContext(occurrence_id=OCCURRENCE_ID, job={"id": JOB_ID, "jobNameInWorker": "TestJob"}, retry_count=0, instance_id="i",
                     abort=_Abort(), sink=lambda _: None)

    assert ctx.resume == 0

    with pytest.raises(RuntimeError, match="only when an async job runs in a Milvaion worker"):
        await ctx.sleep(1)


def test_a_suspension_is_not_a_permanent_failure() -> None:
    from milvaion import PermanentJobError

    assert not issubclass(JobSuspended, PermanentJobError)
    assert json.dumps(int(S.SUSPENDED)) == "8"
