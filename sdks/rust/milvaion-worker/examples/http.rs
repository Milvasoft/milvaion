//! A worker on the HTTP transport, for an API that runs on PostgreSQL only. It needs no RabbitMQ,
//! Kafka or Redis, only the API's address and an API key with the `WorkerGateway.Connect`
//! permission:
//!
//! ```bash
//! MILVAION_BASE_URL=https://milvaion.example.com \
//! MILVAION_API_KEY=<api key> \
//! MILVAION_WORKER_ID=rust-http-worker \
//! cargo run --features http --example http
//! ```

use milvaion_worker::{JobContext, JobError, Transport, Worker, WorkerOptions};
use serde_json::{json, Value};

#[tokio::main]
async fn main() -> Result<(), Box<dyn std::error::Error>> {
    tracing_subscriber::fmt().with_env_filter(std::env::var("RUST_LOG").unwrap_or_else(|_| "info".into())).init();

    // MILVAION_BASE_URL, MILVAION_API_KEY and MILVAION_WORKER_ID are read here.
    let mut options = WorkerOptions::from_env()?;
    options.transport = Transport::Http;

    if options.worker_id.is_empty() {
        options.worker_id = "rust-http-worker".into();
    }

    let mut worker = Worker::new(options)?;

    worker.handle("SdkHttpJob", |ctx: JobContext| async move {
        ctx.info(format!("SdkHttpJob ran on {} over HTTP", ctx.instance_id()));
        Ok::<Value, JobError>(json!({ "ok": true, "language": "rust" }))
    })?;

    worker.run_until_signal().await?;
    Ok(())
}
