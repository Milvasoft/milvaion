"""Durable execution: job code that sleeps for hours or waits for an event without holding a worker.

See docs/githubdocs/WORKER-PROTOCOL.md, "Durable execution".
"""

from __future__ import annotations

import asyncio
import inspect
import json
import re
from collections.abc import Awaitable, Callable
from dataclasses import dataclass
from datetime import datetime, timedelta, timezone
from typing import Any

from .errors import PermanentJobError

PROTOCOL_VERSION = 1
"""The durable protocol version this SDK speaks. A resumed occurrence of a later version fails permanently."""

MAX_RESULT_LENGTH = 256 * 1024
"""The longest result one step may record, as JSON text."""

MAX_CHECKPOINTS = 1000
"""The most durable calls one occurrence may make."""

INLINE_SLEEP_LIMIT = 10.0
"""Sleeps up to this many seconds wait in the worker; longer ones suspend the occurrence."""

KIND_STEP = 0
KIND_SLEEP = 1
KIND_EVENT = 2


class JobSuspended(Exception):  # noqa: N818 - named like JobAborted
    """Raised by a durable call that has to wait: the occurrence is suspended and resumed later.

    Do not catch it. If the code does anyway, every later durable call raises it again and the run still ends as
    suspended."""

    def __init__(self, until: datetime, message: str) -> None:
        super().__init__(message)
        self.until = until


class NonDeterministicReplayError(PermanentJobError):
    """The code took another path on replay than on the run that recorded the checkpoints. Fails the occurrence
    permanently."""


@dataclass(frozen=True)
class DurableEvent:
    """What ``ctx.wait_for_event`` returns."""

    name: str
    received: bool
    """False when the wait timed out."""
    payload: str | None
    """The payload the event carried, as JSON text; None when it timed out or carried none."""

    @property
    def data(self) -> Any:
        """The payload parsed from JSON, or None."""
        return json.loads(self.payload) if self.payload else None


def _prop(source: Any, name: str) -> Any:
    """Reads a property case-insensitively, as everywhere in the job body."""
    if not isinstance(source, dict):
        return None

    lower = name.lower()

    for key, value in source.items():
        if isinstance(key, str) and key.lower() == lower:
            return value

    return None


def _int(value: Any, default: int) -> int:
    return value if isinstance(value, int) and not isinstance(value, bool) else default


def _str(value: Any) -> str | None:
    return value if isinstance(value, str) else None


def parse_durable_state(job: dict[str, Any]) -> dict[str, Any] | None:
    """The ``durable`` property of a job body as ``{version, resume, checkpoints}``, or None on a first run."""
    durable = _prop(job, "durable")

    if not isinstance(durable, dict):
        return None

    checkpoints = _prop(durable, "checkpoints")

    return {
        "version": _int(_prop(durable, "version"), PROTOCOL_VERSION),
        "resume": _int(_prop(durable, "resume"), 0),
        "checkpoints": [_parse_checkpoint(c) for c in checkpoints] if isinstance(checkpoints, list) else [],
    }


def _parse_checkpoint(raw: Any) -> dict[str, Any]:
    return {
        "seq": _int(_prop(raw, "seq"), -1),
        "kind": _int(_prop(raw, "kind"), KIND_STEP),
        "name": _str(_prop(raw, "name")) or "",
        "result": _str(_prop(raw, "result")),
        "until": _str(_prop(raw, "until")),
        "correlation": _str(_prop(raw, "correlation")),
        "done": _prop(raw, "done") is True,
        "timedOut": _prop(raw, "timedOut") is True,
        "createdAt": _str(_prop(raw, "createdAt")) or "1970-01-01T00:00:00Z",
        "doneAt": _str(_prop(raw, "doneAt")),
    }


def durable_job_body(body: bytes | str) -> dict[str, Any] | None:
    """The job body as received, without its ``durable`` property: the API puts the current one in when it resumes."""
    try:
        job = json.loads(body)
    except (ValueError, UnicodeDecodeError):
        return None

    if not isinstance(job, dict):
        return None

    return {key: value for key, value in job.items() if not (isinstance(key, str) and key.lower() == "durable")}


def _iso(value: datetime) -> str:
    return value.astimezone(timezone.utc).isoformat().replace("+00:00", "Z")


_FRACTION = re.compile(r"\.(\d+)")


def _parse_time(value: str | None) -> datetime | None:
    if not value:
        return None

    text = value.strip().replace("Z", "+00:00").replace("z", "+00:00")
    # .NET writes up to 7 fractional digits; fromisoformat takes at most 6 before Python 3.11.
    text = _FRACTION.sub(lambda m: "." + m.group(1)[:6].ljust(6, "0"), text, count=1)

    try:
        parsed = datetime.fromisoformat(text)
    except ValueError:
        return None

    return parsed.replace(tzinfo=timezone.utc) if parsed.tzinfo is None else parsed


def _clean(checkpoint: dict[str, Any]) -> dict[str, Any]:
    """Leaves out the absent optional fields, so the wire message has the shape of the .NET SDK's."""
    return {key: value for key, value in checkpoint.items() if not (key in ("result", "until", "correlation", "doneAt") and value is None)}


def _seconds(value: float | timedelta) -> float:
    return value.total_seconds() if isinstance(value, timedelta) else float(value)


class DurableRuntime:
    """The durable calls of one run of an occurrence: replays what earlier runs recorded, records what this run does,
    and suspends the occurrence when it has to wait."""

    def __init__(self, state: dict[str, Any] | None, *,
                 publish: Callable[[dict[str, Any]], Awaitable[None]] | None = None,
                 sleep: Callable[[float], Awaitable[None]] | None = None,
                 clock: Callable[[], datetime] | None = None) -> None:
        """Raises ``PermanentJobError`` when the state is of a later protocol version."""
        if state is not None and state["version"] > PROTOCOL_VERSION:
            raise PermanentJobError(f"The occurrence was suspended with durable protocol version {state['version']}, and this worker speaks "
                                    f"version {PROTOCOL_VERSION}. Upgrade the worker SDK.")

        self.resume: int = state["resume"] if state is not None else 0
        """The ``resume`` of this run: 0 for the first."""
        self._history: dict[int, dict[str, Any]] = {c["seq"]: c for c in (state or {}).get("checkpoints", [])}
        self._recorded: list[dict[str, Any]] = []
        self._publish = publish
        self._sleep = sleep
        self._clock = clock or (lambda: datetime.now(timezone.utc))
        self._next = 0
        self._busy = False
        self._suspension: tuple[datetime, int | None] | None = None

    @property
    def suspension(self) -> tuple[datetime, int | None] | None:
        """Set once the code has to wait: when to resume at the latest, and the position of the event wait."""
        return self._suspension

    @property
    def checkpoints(self) -> list[dict[str, Any]]:
        """The checkpoints this run recorded or finished."""
        return list(self._recorded)

    def build_report(self) -> dict[str, Any] | None:
        """The ``durable`` property of the Suspended status, or None if the run did not suspend."""
        if self._suspension is None:
            return None

        until, wait_seq = self._suspension
        report: dict[str, Any] = {"version": PROTOCOL_VERSION, "checkpoints": [_clean(c) for c in self._recorded], "suspendUntil": _iso(until)}

        if wait_seq is not None:
            report["waitSeq"] = wait_seq

        return report

    async def step(self, name: str, fn: Callable[[], Any]) -> Any:
        if not callable(fn):
            raise TypeError("A durable step needs a function.")

        _validate_name(name, "step")
        self._enter()

        try:
            seq = self._next
            recorded = self._history.get(seq)

            if recorded is not None and recorded["done"]:
                _match(recorded, KIND_STEP, name, seq)
                self._next += 1

                return _read_result(recorded.get("result"), name, seq)

            if recorded is not None:
                _match(recorded, KIND_STEP, name, seq)

            _check_room(seq)

            started = self._clock()
            value = fn()

            if inspect.isawaitable(value):
                value = await value

            try:
                text = None if value is None else json.dumps(value)
            except (TypeError, ValueError) as error:
                raise PermanentJobError(f"The result of step '{name}' cannot be stored as JSON: {error}") from error

            if text is not None and len(text) > MAX_RESULT_LENGTH:
                raise PermanentJobError(f"The result of step '{name}' is {len(text)} characters as JSON; a step may record at most {MAX_RESULT_LENGTH}. "
                                        "Store large data elsewhere (files, the key/value store) and return a reference.")

            self._next += 1

            await self._record({
                "seq": seq, "kind": KIND_STEP, "name": name, "result": text, "until": None, "correlation": None,
                "done": True, "timedOut": False, "createdAt": _iso(started), "doneAt": _iso(self._clock()),
            }, publish=True)

            # The first run returns what a replay returns.
            return _read_result(text, name, seq)
        finally:
            self._busy = False

    async def sleep(self, duration: float | timedelta) -> None:
        seconds = _seconds(duration)

        if seconds != seconds or seconds < 0:
            raise ValueError("A sleep cannot be negative.")

        self._enter()

        try:
            seq = self._next
            now = self._clock()
            recorded = self._history.get(seq)

            if recorded is not None:
                _match(recorded, KIND_SLEEP, "sleep", seq)
                until = _parse_time(recorded.get("until")) or now

                if recorded["done"] or until <= now:
                    self._next += 1

                    if not recorded["done"]:
                        await self._record(_finished(recorded, now), publish=True)

                    return

                # Sent again before the timer was due, for example after a crash: wait for the rest of it.
                self._suspend(until, None, f"Sleeping until {_iso(until)}.")

            _check_room(seq)
            until = now + timedelta(seconds=seconds)

            if seconds <= INLINE_SLEEP_LIMIT:
                await (self._sleep or asyncio.sleep)(seconds)

                self._next += 1

                await self._record({
                    "seq": seq, "kind": KIND_SLEEP, "name": "sleep", "result": None, "until": _iso(until), "correlation": None,
                    "done": True, "timedOut": False, "createdAt": _iso(now), "doneAt": _iso(self._clock()),
                }, publish=True)
                return

            await self._record({
                "seq": seq, "kind": KIND_SLEEP, "name": "sleep", "result": None, "until": _iso(until), "correlation": None,
                "done": False, "timedOut": False, "createdAt": _iso(now), "doneAt": None,
            }, publish=False)

            self._suspend(until, None, f"Sleeping until {_iso(until)}.")
        finally:
            self._busy = False

    async def wait_for_event(self, name: str, timeout: float | timedelta, correlation: str | None = None) -> DurableEvent:
        _validate_name(name, "event")
        seconds = _seconds(timeout)

        if not seconds > 0:
            raise ValueError("The timeout must be positive.")

        if correlation is not None and len(correlation) > 200:
            raise ValueError("A correlation is at most 200 characters.")

        self._enter()

        try:
            seq = self._next
            now = self._clock()
            recorded = self._history.get(seq)

            if recorded is not None:
                _match(recorded, KIND_EVENT, name, seq)

                if recorded["done"]:
                    self._next += 1
                    timed_out = bool(recorded.get("timedOut"))

                    return DurableEvent(name, not timed_out, None if timed_out else recorded.get("result"))

                until = _parse_time(recorded.get("until")) or now

                if until <= now:
                    self._next += 1
                    await self._record({**_finished(recorded, now), "timedOut": True}, publish=True)

                    return DurableEvent(name, False, None)

                self._suspend(until, seq, f"Waiting for event '{name}' until {_iso(until)}.")

            _check_room(seq)
            until = now + timedelta(seconds=seconds)

            await self._record({
                "seq": seq, "kind": KIND_EVENT, "name": name, "result": None, "until": _iso(until), "correlation": correlation,
                "done": False, "timedOut": False, "createdAt": _iso(now), "doneAt": None,
            }, publish=False)

            self._suspend(until, seq, f"Waiting for event '{name}' until {_iso(until)}.")
        finally:
            self._busy = False

    def _enter(self) -> None:
        """Durable calls run one at a time, and none after the run suspended: code that swallowed the suspension is told
        again. Sets the busy flag; the caller clears it."""
        if self._suspension is not None:
            raise JobSuspended(self._suspension[0], "The occurrence is suspended; durable calls are not possible until it is resumed.")

        if self._busy:
            raise RuntimeError("Durable calls must not run in parallel: await each one before the next, so every replay makes them in the same order.")

        self._busy = True

    async def _record(self, checkpoint: dict[str, Any], *, publish: bool) -> None:
        self._history[checkpoint["seq"]] = checkpoint
        self._recorded.append(checkpoint)

        if publish and self._publish is not None:
            await self._publish(_clean(checkpoint))

    def _suspend(self, until: datetime, wait_seq: int | None, reason: str) -> None:
        self._suspension = (until, wait_seq)

        raise JobSuspended(until, reason)


def _read_result(text: str | None, name: str, seq: int) -> Any:
    if not text:
        return None

    try:
        return json.loads(text)
    except ValueError as error:
        raise NonDeterministicReplayError(f"The recorded result of step '{name}' (position {seq}) cannot be read: {error}") from error


def _finished(checkpoint: dict[str, Any], now: datetime) -> dict[str, Any]:
    return {**checkpoint, "done": True, "doneAt": _iso(now)}


def _check_room(seq: int) -> None:
    if seq >= MAX_CHECKPOINTS:
        raise PermanentJobError(f"An occurrence may make at most {MAX_CHECKPOINTS} durable calls. Split the work into several jobs or workflow steps.")


def _validate_name(name: Any, what: str) -> None:
    if not isinstance(name, str) or not name.strip():
        raise ValueError(f"A durable {what} needs a name.")

    if len(name) > 100:
        raise ValueError(f"A durable {what} name is at most 100 characters.")


def _match(recorded: dict[str, Any], kind: int, name: str, seq: int) -> None:
    if recorded["kind"] == kind and recorded["name"] == name:
        return

    raise NonDeterministicReplayError(
        f"Durable replay does not match at position {seq}: the code called {_describe(kind, name)}, but the occurrence recorded "
        f"{_describe(recorded['kind'], recorded['name'])} there. The code between durable calls must take the same path on every replay: "
        "read the clock, random numbers and outside data inside a step, and do not reorder, rename or remove steps of occurrences that "
        "are still suspended.")


def _describe(kind: int, name: str) -> str:
    if kind == KIND_STEP:
        return f"step '{name}'"

    if kind == KIND_SLEEP:
        return "a sleep"

    return f"a wait for event '{name}'"
