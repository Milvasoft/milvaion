from __future__ import annotations

import logging
import os
import re
import secrets
from dataclasses import dataclass, field
from typing import Any

from .gateway import TRANSPORT_HTTP, HttpOptions, ResolvedHttp, http_options_from_env, resolve_http
from .kafka import TRANSPORT_KAFKA, TRANSPORT_RABBITMQ, KafkaOptions, ResolvedKafka, kafka_options_from_env, resolve_kafka
from .protocol import QUEUE_JOBS

DEFAULT_KEY_PREFIX = "Milvaion:JobScheduler:"


@dataclass
class WorkerOptions:
    """Worker configuration. Only ``worker_id`` is required."""

    worker_id: str
    """Identifies the worker application. Use the same value on every replica."""
    rabbitmq_url: str = "amqp://guest:guest@localhost:5672/"
    queue_type: str = "classic"
    """Must match the API's MilvaionConfig:RabbitMQ:QueueType: "classic" or "quorum"."""
    redis_url: str | None = "redis://localhost:6379"
    """Redis carries cancellation requests; on RabbitMQ the worker also checks there that the scheduler still knows it. None disables both."""
    redis_key_prefix: str = DEFAULT_KEY_PREFIX
    """Must match the API's MilvaionConfig:Redis:KeyPrefix."""
    max_parallel_jobs: int = field(default_factory=lambda: (os.cpu_count() or 1) * 2)
    """Capacity reported for this instance."""
    execution_timeout: float | None = 3600
    """Default job timeout in seconds. None or 0 disables it."""
    heartbeat_interval: float = 30
    job_heartbeat_interval: float = 60
    """Keeps long jobs from being flagged as zombies. 0 disables it."""
    shutdown_timeout: float = 30
    """How long stop() lets running jobs finish before returning them to the queue."""
    startup_timeout: float = 30
    """How long start() waits for the broker and Redis."""
    version: str = "1.0.0"
    instance_id: str | None = None
    """Overrides the generated "{worker_id}-{8 hex}" id. Must be unique per process."""
    logger: logging.Logger | None = None
    transport: str = TRANSPORT_RABBITMQ
    """The message broker: "rabbitmq" (default) or "kafka", or "http" for the API's worker gateway (PostgreSQL-only
    mode). The API and every worker of a deployment must use the same one."""
    kafka: KafkaOptions | None = None
    """Kafka settings, used when ``transport`` is "kafka". Needs ``pip install milvaion-worker[kafka]``."""
    kafka_resolved: ResolvedKafka | None = field(default=None, init=False, repr=False, compare=False)
    http: HttpOptions | None = None
    """Worker gateway settings, used when ``transport`` is "http". No broker and no Redis is used then."""
    http_resolved: ResolvedHttp | None = field(default=None, init=False, repr=False, compare=False)

    def __post_init__(self) -> None:
        self.worker_id = (self.worker_id or "").strip()

        if not self.worker_id:
            raise ValueError("worker_id is required")

        self.queue_type = (self.queue_type or "classic").strip().lower()

        if self.queue_type not in ("classic", "quorum"):
            raise ValueError(f'queue_type must be "classic" or "quorum", got {self.queue_type!r}')

        if self.max_parallel_jobs <= 0:
            raise ValueError(f"max_parallel_jobs must be positive, got {self.max_parallel_jobs}")

        self.transport = (self.transport or TRANSPORT_RABBITMQ).strip().lower()

        if self.transport not in (TRANSPORT_RABBITMQ, TRANSPORT_KAFKA, TRANSPORT_HTTP):
            raise ValueError(f'transport must be "rabbitmq", "kafka" or "http", got {self.transport!r}')

        if self.transport == TRANSPORT_KAFKA:
            self.kafka_resolved = resolve_kafka(self.kafka, self.max_parallel_jobs)

        if self.transport == TRANSPORT_HTTP:
            self.http_resolved = resolve_http(self.http)

        if not self.instance_id:
            self.instance_id = f"{self.worker_id}-{secrets.token_hex(4)}"

        if self.logger is None:
            self.logger = logging.getLogger("milvaion")

    @property
    def cancellation_channel(self) -> str:
        return f"{self.redis_key_prefix}cancellation_channel"

    @classmethod
    def from_env(cls, **overrides: Any) -> WorkerOptions:
        """Reads MILVAION_WORKER_ID, MILVAION_RABBITMQ_URL, MILVAION_RABBITMQ_QUEUE_TYPE,
        MILVAION_REDIS_URL ("false" disables Redis), MILVAION_REDIS_KEY_PREFIX,
        MILVAION_MAX_PARALLEL_JOBS, MILVAION_EXECUTION_TIMEOUT_SECONDS,
        MILVAION_HEARTBEAT_INTERVAL_SECONDS, MILVAION_TRANSPORT and the MILVAION_KAFKA_* and
        MILVAION_HTTP_* variables (see the README). Keyword arguments win over the environment; a
        ``kafka`` or ``http`` argument replaces the settings of that transport read from the
        environment as a whole."""
        env: dict[str, Any] = {}
        mapping = {
            "MILVAION_WORKER_ID": ("worker_id", str),
            "MILVAION_RABBITMQ_URL": ("rabbitmq_url", str),
            "MILVAION_RABBITMQ_QUEUE_TYPE": ("queue_type", str),
            "MILVAION_TRANSPORT": ("transport", str),
            "MILVAION_REDIS_KEY_PREFIX": ("redis_key_prefix", str),
            "MILVAION_MAX_PARALLEL_JOBS": ("max_parallel_jobs", int),
            "MILVAION_EXECUTION_TIMEOUT_SECONDS": ("execution_timeout", float),
            "MILVAION_HEARTBEAT_INTERVAL_SECONDS": ("heartbeat_interval", float),
        }

        for key, (name, convert) in mapping.items():
            value = os.environ.get(key, "").strip()

            if value:
                try:
                    env[name] = convert(value)
                except ValueError as error:
                    raise ValueError(f"{key} must be a number, got {value!r}") from error

        redis_url = os.environ.get("MILVAION_REDIS_URL", "").strip()

        if redis_url.lower() == "false":
            env["redis_url"] = None
        elif redis_url:
            env["redis_url"] = redis_url

        transport = (overrides.get("transport") or env.get("transport") or "").strip().lower()

        if "kafka" not in overrides and transport == TRANSPORT_KAFKA:
            env["kafka"] = kafka_options_from_env()

        if "http" not in overrides and transport == TRANSPORT_HTTP:
            env["http"] = http_options_from_env()

        env.update(overrides)
        env.setdefault("worker_id", "")

        return cls(**env)


@dataclass
class JobOptions:
    """Configuration of one job type. Defaults apply to fields left as None."""

    routing_pattern: str | None = None
    """Default: "{worker_id}.{name without Job}.*"."""
    consumer_id: str | None = None
    """Default: "{name without Job}-consumer"."""
    max_parallel_jobs: int | None = None
    """Jobs of this type that may run at once on this instance (prefetch). Default: min(10, worker max)."""
    execution_timeout: float | None = None
    """Seconds. A timeout set on the job in the dashboard wins. 0 disables it. Default: the worker default."""
    max_retries: int = 3
    """Retries after the first failure before the job goes to the dead letter queue."""
    base_retry_delay: float = 5
    """Retry n waits base_retry_delay * 2^(n-1) seconds."""
    data_schema: dict[str, Any] | str | None = None
    """JSON Schema of the job data; the dashboard builds the job data form from it."""
    result_schema: dict[str, Any] | str | None = None


@dataclass
class ResolvedJob:
    name: str
    handler: Any
    routing_pattern: str
    queue: str
    consumer_id: str
    max_parallel_jobs: int
    execution_timeout: float
    max_retries: int
    base_retry_delay: float
    data_schema: dict[str, Any] | str | None
    result_schema: dict[str, Any] | str | None


def resolve_job(name: str, handler: Any, options: JobOptions, worker: WorkerOptions) -> ResolvedJob:
    max_parallel = options.max_parallel_jobs or min(10, worker.max_parallel_jobs)

    if not 1 <= max_parallel <= 65535:
        raise ValueError(f"max_parallel_jobs of job {name!r} must be between 1 and 65535, got {max_parallel}")

    pattern = (options.routing_pattern or "").strip() or generate_routing_pattern(name, worker.worker_id)
    timeout = options.execution_timeout if options.execution_timeout is not None else worker.execution_timeout

    return ResolvedJob(
        name=name,
        handler=handler,
        routing_pattern=pattern,
        queue=queue_name_for_pattern(pattern),
        consumer_id=options.consumer_id or f"{_trim_job_suffix(name).lower()}-consumer",
        max_parallel_jobs=max_parallel,
        execution_timeout=timeout or 0,
        max_retries=max(0, options.max_retries),
        base_retry_delay=max(0.0, options.base_retry_delay),
        data_schema=options.data_schema,
        result_schema=options.result_schema,
    )


def generate_routing_pattern(job_name: str, worker_id: str) -> str:
    """The routing pattern a job gets when it does not set one, identical to the .NET SDK:
    "SendEmailJob" in worker "Mail-Worker" becomes "mail-worker.sendemail.*"."""
    return f"{worker_id.lower()}.{_trim_job_suffix(job_name).lower()}.*"


def queue_name_for_pattern(pattern: str) -> str:
    """The queue a job type is consumed from."""
    return f"{QUEUE_JOBS}.{pattern.replace('*', 'wildcard').replace('#', 'all')}"


def _trim_job_suffix(name: str) -> str:
    return re.sub(r"job$", "", name, flags=re.IGNORECASE)


__all__ = [
    "HttpOptions",
    "JobOptions",
    "KafkaOptions",
    "WorkerOptions",
    "generate_routing_pattern",
    "queue_name_for_pattern",
]
