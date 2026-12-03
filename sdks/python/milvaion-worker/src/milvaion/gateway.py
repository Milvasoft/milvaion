"""Client of the API's worker gateway, used by the ``http`` transport (PostgreSQL-only mode).

The gateway is described in docs/portaldocs/37-worker-gateway.md in the repository. Only the
standard library is used: a small asyncio HTTP/1.1 client with keep-alive connections, so the
``http`` transport needs neither a broker client nor Redis.
"""

from __future__ import annotations

import asyncio
import contextlib
import json
import logging
import os
import ssl
from collections.abc import Callable
from dataclasses import dataclass, field
from typing import Any
from urllib.parse import quote, urlsplit

from .protocol import QUEUE_STATUS_UPDATES, QUEUE_WORKER_HEARTBEAT, QUEUE_WORKER_LOGS, QUEUE_WORKER_REGISTRATION, SDK_VERSION

TRANSPORT_HTTP = "http"

GATEWAY_PATH = "/api/v1/worker-gateway/"
MAX_WAIT_SECONDS = 30
MAX_LOGS_PER_REQUEST = 1000

SETTLE_ACK = 0
SETTLE_REQUEUE = 1
SETTLE_RETRY = 2
SETTLE_DEAD_LETTER = 3

_ATTEMPTS = 3
_MAX_HEADER_BYTES = 64 * 1024
_MAX_IDLE_CONNECTIONS = 8


@dataclass
class HttpOptions:
    """Connection to the API's worker gateway, used when ``transport`` is "http"."""

    base_url: str | None = None
    """Address of the API, with its base path if it has one, e.g. "https://milvaion.example.com"."""
    api_key: str | None = field(default=None, repr=False)
    """API key with the WorkerGateway.Connect permission, sent in the X-ApiKey header."""
    request_timeout: float = 30
    """Timeout of one request in seconds, on top of the time a long poll waits."""
    lease_wait: float = 20
    """How long a request for jobs waits for one, in seconds (at most 30)."""


@dataclass
class ResolvedHttp:
    base_url: str
    api_key: str = field(repr=False)
    request_timeout: float
    lease_wait: int


def resolve_http(options: HttpOptions | None) -> ResolvedHttp:
    """Validates the options and fills in the defaults."""
    o = options or HttpOptions()
    base_url = (o.base_url or "").strip()
    parts = urlsplit(base_url)

    if parts.scheme.lower() not in ("http", "https") or not parts.hostname:
        raise ValueError("http.base_url must be the http(s) address of the Milvaion API")

    api_key = (o.api_key or "").strip()

    if not api_key:
        raise ValueError("http.api_key is required")

    if any(c in api_key for c in "\r\n\0"):
        raise ValueError("http.api_key must not contain line breaks")

    timeout = 30.0 if o.request_timeout is None else float(o.request_timeout)
    wait = 20.0 if o.lease_wait is None else float(o.lease_wait)

    return ResolvedHttp(
        base_url=base_url.rstrip("/"),
        api_key=api_key,
        request_timeout=max(1.0, timeout),
        lease_wait=int(min(MAX_WAIT_SECONDS, max(0.0, wait))),
    )


def http_options_from_env(env: Callable[[str], str] | None = None) -> HttpOptions:
    """Reads MILVAION_HTTP_BASE_URL (or MILVAION_BASE_URL), MILVAION_HTTP_API_KEY (or MILVAION_API_KEY), MILVAION_HTTP_REQUEST_TIMEOUT_SECONDS
    and MILVAION_HTTP_LEASE_WAIT_SECONDS."""
    get = env or (lambda key: os.environ.get(key, "").strip())

    def number(key: str) -> float | None:
        value = get(key)

        if not value:
            return None

        try:
            return float(value)
        except ValueError as error:
            raise ValueError(f"{key} must be a number, got {value!r}") from error

    options = HttpOptions(base_url=get("MILVAION_HTTP_BASE_URL") or get("MILVAION_BASE_URL") or None,
                          api_key=get("MILVAION_HTTP_API_KEY") or get("MILVAION_API_KEY") or None)
    timeout = number("MILVAION_HTTP_REQUEST_TIMEOUT_SECONDS")
    wait = number("MILVAION_HTTP_LEASE_WAIT_SECONDS")

    if timeout is not None:
        options.request_timeout = timeout

    if wait is not None:
        options.lease_wait = wait

    return options


@dataclass
class RenewResult:
    """Answer of a lease renewal."""

    renewed: int
    """How many of the leases were still held."""
    lost: list[int] = field(default_factory=list)
    """Message ids whose lease was not held any more: another instance may run them now."""


class GatewayError(Exception):
    """The gateway answered with an error status."""

    def __init__(self, status: int, message: str) -> None:
        super().__init__(message)
        self.status = status


class GatewayTimeout(TimeoutError):
    """The gateway did not answer in time."""


def is_transient(error: BaseException) -> bool:
    """Whether a failed request may succeed when it is sent again."""
    if isinstance(error, GatewayError):
        return error.status >= 500 or error.status in (408, 429)

    return isinstance(error, (OSError, asyncio.TimeoutError, TimeoutError, asyncio.IncompleteReadError, _ProtocolError))


class GatewayClient:
    """Talks to ``{base_url}/api/v1/worker-gateway``. Redirects are not followed: they would send
    the API key to another address."""

    def __init__(self, settings: ResolvedHttp, worker_id: str, logger: logging.Logger, instance_id: str = "") -> None:
        self.settings = settings
        self.worker_id = worker_id
        self.instance_id = instance_id
        self.logger = logger
        self.retry_delay: float = 1
        """Seconds before the n-th repeat of a failed request is n times this."""
        self._http = _HttpClient(settings.base_url, {"X-ApiKey": settings.api_key})

    @property
    def lease_wait(self) -> int:
        return self.settings.lease_wait

    async def ping(self) -> None:
        await self._send("GET", "ping", None, 0)

    async def publish(self, queue: str, body: bytes) -> None:
        """Sends a worker message that a broker would carry in ``queue``."""
        if queue == QUEUE_WORKER_REGISTRATION:
            path = "register"
        elif queue == QUEUE_WORKER_HEARTBEAT:
            path = "heartbeat"
        elif queue == QUEUE_STATUS_UPDATES:
            path = "status"
        elif queue == QUEUE_WORKER_LOGS:
            path = f"logs?workerId={quote(self.worker_id, safe='')}"
        else:
            raise ValueError(f"Queue {queue!r} is not available over HTTP.")

        # A late heartbeat is worthless: the next one replaces it.
        await self._post_with_retry(path, body, 1 if queue == QUEUE_WORKER_HEARTBEAT else _ATTEMPTS)

    async def lease(self, max_jobs: int, excluded_job_types: list[str]) -> dict[str, Any]:
        return await self._post_json("lease", {
            "workerId": self.worker_id,
            # The API records the instance as the holder of the lease and refuses settles and status updates
            # from an earlier holder.
            "instanceId": self.instance_id,
            "maxJobs": max_jobs,
            "waitSeconds": self.lease_wait,
            "excludedJobTypes": excluded_job_types,
        }, self.lease_wait)

    async def renew(self, leases: list[dict[str, Any]]) -> RenewResult:
        """Renews the leases; the result says how many were still held and which were lost."""
        response = await self._post_json("renew", {"workerId": self.worker_id, "leases": leases}, 0)
        lost = get_property(response, "lost")

        # Older API versions do not send "lost".
        return RenewResult(renewed=int(get_property(response, "renewed") or 0),
                           lost=[int(i) for i in lost if isinstance(i, int) and not isinstance(i, bool)] if isinstance(lost, list) else [])

    async def settle(self, request: dict[str, Any]) -> bool:
        """Settles a job. False if its lease is not held any more (409)."""
        body = json.dumps({"workerId": self.worker_id, **request}).encode()

        try:
            await self._post_with_retry("settle", body, _ATTEMPTS)
        except GatewayError as error:
            if error.status == 409:
                return False

            raise

        return True

    async def cancellations(self, occurrence_ids: list[str], wait_seconds: int) -> list[str]:
        response = await self._post_json("cancellations", {
            "workerId": self.worker_id, "occurrenceIds": occurrence_ids, "waitSeconds": wait_seconds,
        }, wait_seconds)

        return [str(i) for i in (get_property(response, "occurrenceIds") or [])]

    async def close(self) -> None:
        await self._http.close()

    async def _post_json(self, path: str, body: dict[str, Any], wait: float) -> dict[str, Any]:
        content = await self._send("POST", path, json.dumps(body).encode(), wait)

        try:
            value = json.loads(content) if content else {}
        except ValueError as error:
            raise _ProtocolError(f"The worker gateway answered {path} with a body that is not JSON.") from error

        return value if isinstance(value, dict) else {}

    async def _post_with_retry(self, path: str, body: bytes, attempts: int) -> None:
        attempt = 1

        while True:
            try:
                await self._send("POST", path, body, 0)
                return
            except Exception as error:
                if attempt >= attempts or not is_transient(error):
                    raise

                self.logger.debug("Gateway request %s failed (attempt %d/%d): %s", path.split("?")[0], attempt, attempts, error)
                await asyncio.sleep(self.retry_delay * attempt)
                attempt += 1

    async def _send(self, method: str, path: str, body: bytes | None, wait: float) -> bytes:
        name = path.split("?")[0]

        try:
            status, content = await asyncio.wait_for(self._http.request(method, GATEWAY_PATH + path, body), wait + self.settings.request_timeout)
        except asyncio.TimeoutError as error:
            raise GatewayTimeout(f"The worker gateway did not answer {name} in time.") from error

        if not 200 <= status < 300:
            raise GatewayError(status, f"The worker gateway answered {status} to {name}: {_read_message(content)}")

        return content


def get_property(value: dict[str, Any], name: str) -> Any:
    """Reads a property case-insensitively, as the API's JSON settings do."""
    if name in value:
        return value[name]

    lower = name.lower()

    for key, item in value.items():
        if isinstance(key, str) and key.lower() == lower:
            return item

    return None


def _read_message(content: bytes) -> str:
    try:
        value = json.loads(content)
    except ValueError:
        return ""

    message = get_property(value, "message") if isinstance(value, dict) else None

    return message if isinstance(message, str) else ""



class _ProtocolError(ConnectionError):
    """The server's answer is not valid HTTP."""


@dataclass(eq=False)
class _Connection:
    reader: asyncio.StreamReader
    writer: asyncio.StreamWriter

    def close(self) -> None:
        with contextlib.suppress(Exception):
            self.writer.close()


class _HttpClient:
    """Minimal HTTP/1.1 client: JSON requests, keep-alive, Content-Length and chunked answers."""

    def __init__(self, base_url: str, headers: dict[str, str]) -> None:
        parts = urlsplit(base_url)
        self._tls = parts.scheme.lower() == "https"
        self._host = parts.hostname or ""
        self._port = parts.port or (443 if self._tls else 80)
        host = f"[{self._host}]" if ":" in self._host else self._host
        self._host_header = host if parts.port is None else f"{host}:{parts.port}"
        self._base_path = parts.path.rstrip("/")
        self._headers = headers
        self._ssl: ssl.SSLContext | None = ssl.create_default_context() if self._tls else None
        self._idle: list[_Connection] = []
        self._closed = False

    async def request(self, method: str, path: str, body: bytes | None) -> tuple[int, bytes]:
        connection = self._take_idle()

        if connection is not None:
            try:
                return await self._exchange(connection, method, path, body)
            except _StaleConnection:
                pass  # The server closed the idle connection; send once more on a new one.

        connection = await self._open()

        try:
            return await self._exchange(connection, method, path, body)
        except _StaleConnection as error:
            raise ConnectionResetError("The worker gateway closed the connection without answering.") from error

    async def close(self) -> None:
        self._closed = True
        idle, self._idle = self._idle, []

        for connection in idle:
            connection.close()

    def _take_idle(self) -> _Connection | None:
        while self._idle:
            connection = self._idle.pop()

            if not connection.reader.at_eof() and not connection.writer.is_closing():
                return connection

            connection.close()

        return None

    async def _open(self) -> _Connection:
        reader, writer = await asyncio.open_connection(self._host, self._port, ssl=self._ssl,
                                                       server_hostname=self._host if self._ssl else None, limit=_MAX_HEADER_BYTES)
        return _Connection(reader, writer)

    async def _exchange(self, connection: _Connection, method: str, path: str, body: bytes | None) -> tuple[int, bytes]:
        keep = False

        try:
            lines = [f"{method} {self._base_path}{path} HTTP/1.1", f"Host: {self._host_header}", "Accept: application/json",
                     f"User-Agent: milvaion-worker-python/{SDK_VERSION}", "Connection: keep-alive"]
            lines += [f"{name}: {value}" for name, value in self._headers.items()]

            if body is not None:
                lines += ["Content-Type: application/json; charset=utf-8", f"Content-Length: {len(body)}"]

            try:
                connection.writer.write(("\r\n".join(lines) + "\r\n\r\n").encode("latin-1") + (body or b""))
                await connection.writer.drain()
                status_line = await connection.reader.readline()
            except (ConnectionError, asyncio.IncompleteReadError) as error:
                raise _StaleConnection() from error

            if not status_line:
                raise _StaleConnection()

            status, headers = await self._read_head(connection.reader, status_line)
            content, complete = await self._read_body(connection.reader, method, status, headers)
            version_11 = status_line.startswith(b"HTTP/1.1")
            connection_header = headers.get("connection", "").lower()
            keep = complete and version_11 and "close" not in connection_header and not self._closed

            return status, content
        finally:
            if keep and len(self._idle) < _MAX_IDLE_CONNECTIONS:
                self._idle.append(connection)
            else:
                connection.close()

    @staticmethod
    async def _read_head(reader: asyncio.StreamReader, status_line: bytes) -> tuple[int, dict[str, str]]:
        while True:
            parts = status_line.decode("latin-1").split(" ", 2)

            if len(parts) < 2 or not parts[0].startswith("HTTP/") or not parts[1].isdigit():
                raise _ProtocolError(f"Invalid HTTP status line: {status_line[:100]!r}")

            status = int(parts[1])
            headers: dict[str, str] = {}
            size = 0

            while True:
                line = await reader.readline()
                size += len(line)

                if not line:
                    raise asyncio.IncompleteReadError(b"", None)

                if size > _MAX_HEADER_BYTES:
                    raise _ProtocolError("The HTTP answer has too many headers.")

                if line in (b"\r\n", b"\n"):
                    break

                name, _, value = line.decode("latin-1").partition(":")
                headers[name.strip().lower()] = value.strip()

            if 100 <= status < 200:
                status_line = await reader.readline()
                continue

            return status, headers

    @staticmethod
    async def _read_body(reader: asyncio.StreamReader, method: str, status: int, headers: dict[str, str]) -> tuple[bytes, bool]:
        """Returns the body and whether the connection can carry another request."""
        if method == "HEAD" or status in (204, 304):
            return b"", True

        if "chunked" in headers.get("transfer-encoding", "").lower():
            chunks: list[bytes] = []

            while True:
                size_line = await reader.readline()

                try:
                    size = int(size_line.split(b";")[0].strip(), 16)
                except ValueError as error:
                    raise _ProtocolError("Invalid chunk size in the HTTP answer.") from error

                if size == 0:
                    while (await reader.readline()) not in (b"\r\n", b"\n", b""):
                        pass  # trailers

                    return b"".join(chunks), True

                chunks.append(await reader.readexactly(size))
                await reader.readexactly(2)

        length = headers.get("content-length")

        if length is not None:
            try:
                count = int(length)
            except ValueError as error:
                raise _ProtocolError("Invalid Content-Length in the HTTP answer.") from error

            return await reader.readexactly(count), True

        return await reader.read(), False


class _StaleConnection(Exception):
    """The connection broke before any answer arrived."""
