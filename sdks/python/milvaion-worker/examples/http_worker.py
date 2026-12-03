"""Sample worker on the API's worker gateway (PostgreSQL-only mode): no broker and no Redis.

    MILVAION_BASE_URL=https://milvaion.example.com \
    MILVAION_API_KEY=<api key with WorkerGateway.Connect> \
    MILVAION_WORKER_ID=py-http-worker \
    python examples/http_worker.py

Run it from the SDK folder after ``pip install -e .`` (or with ``PYTHONPATH=src``).
"""

from __future__ import annotations

import logging
import os
import sys

from milvaion import HttpOptions, JobContext, Worker, WorkerOptions

logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(name)s: %(message)s")


def required(name: str) -> str:
    value = os.environ.get(name, "").strip()

    if not value:
        sys.exit(f"Set {name}.")

    return value


worker = Worker(WorkerOptions(
    worker_id=required("MILVAION_WORKER_ID"),
    transport="http",
    http=HttpOptions(base_url=required("MILVAION_BASE_URL"), api_key=required("MILVAION_API_KEY")),
))


@worker.job("SdkHttpJob")
async def sdk_http_job(ctx: JobContext) -> dict:
    ctx.log("SdkHttpJob ran on the Python SDK over HTTP")

    return {"ok": True, "language": "python"}


if __name__ == "__main__":
    worker.run()
