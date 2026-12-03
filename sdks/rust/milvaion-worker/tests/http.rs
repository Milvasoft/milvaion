//! Runs jobs end to end over the HTTP transport against an in-process fake of the API's worker
//! gateway. Needs the `http` feature: `cargo test --features http --test http`.

#![cfg(feature = "http")]

use milvaion_worker::{HttpOptions, JobContext, JobError, JobOptions, Transport, Worker, WorkerError, WorkerOptions};
use serde_json::{json, Value};
use std::collections::{HashMap, HashSet, VecDeque};
use std::future::Future;
use std::sync::atomic::{AtomicUsize, Ordering};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};
use tokio::io::{AsyncReadExt, AsyncWriteExt};
use tokio::net::{TcpListener, TcpStream};

const WORKER_ID: &str = "http-worker";
const API_KEY: &str = "test-api-key";
const BASE_PATH: &str = "/milvaion";

#[derive(Debug, Clone)]
struct Request {
    method: String,
    /// Path below the gateway, with its query, for example `lease` or `logs?workerId=w`.
    path: String,
    headers: HashMap<String, String>,
    body: Value,
}

/// Plays the part of the API's `/api/v1/worker-gateway`.
#[derive(Default)]
struct Gateway {
    requests: Mutex<Vec<Request>>,
    jobs: Mutex<VecDeque<Value>>,
    cancelled: Mutex<HashSet<String>>,
    /// Status codes for the next settlements; 200 when empty.
    settle_answers: Mutex<VecDeque<u16>>,
    lease_seconds: Mutex<i64>,
    refuse_key: bool,
    /// Message ids the next renewal that carries them reports as lost, once.
    lost: Mutex<HashSet<i64>>,
    /// How long renewals take to answer.
    renew_delay: Mutex<Duration>,
}

impl Gateway {
    async fn start(refuse_key: bool) -> (Arc<Self>, String) {
        let gateway = Arc::new(Gateway { refuse_key, lease_seconds: Mutex::new(60), ..Default::default() });
        let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
        let url = format!("http://{}{BASE_PATH}/", listener.local_addr().unwrap());
        let server = gateway.clone();

        tokio::spawn(async move {
            while let Ok((stream, _)) = listener.accept().await {
                tokio::spawn(server.clone().serve(stream));
            }
        });

        (gateway, url)
    }

    /// HTTP/1.1 with keep-alive and Content-Length bodies, which is what the worker sends.
    async fn serve(self: Arc<Self>, mut stream: TcpStream) {
        let mut buffer = Vec::new();

        loop {
            let head_end = loop {
                if let Some(end) = buffer.windows(4).position(|w| w == b"\r\n\r\n") {
                    break end;
                }

                let mut chunk = [0u8; 4096];
                match stream.read(&mut chunk).await {
                    Ok(0) | Err(_) => return,
                    Ok(n) => buffer.extend_from_slice(&chunk[..n]),
                }
            };

            let head = String::from_utf8_lossy(&buffer[..head_end]).to_string();
            let mut lines = head.split("\r\n");
            let mut start = lines.next().unwrap_or_default().split(' ');
            let method = start.next().unwrap_or_default().to_string();
            let target = start.next().unwrap_or_default().to_string();
            let headers: HashMap<String, String> = lines
                .filter_map(|line| line.split_once(':'))
                .map(|(k, v)| (k.trim().to_ascii_lowercase(), v.trim().to_string()))
                .collect();
            let length: usize = headers.get("content-length").and_then(|v| v.parse().ok()).unwrap_or(0);

            while buffer.len() < head_end + 4 + length {
                let mut chunk = [0u8; 4096];
                match stream.read(&mut chunk).await {
                    Ok(0) | Err(_) => return,
                    Ok(n) => buffer.extend_from_slice(&chunk[..n]),
                }
            }

            let body: Value =
                serde_json::from_slice(&buffer[head_end + 4..head_end + 4 + length]).unwrap_or(Value::Null);
            buffer.drain(..head_end + 4 + length);

            let prefix = format!("{BASE_PATH}/api/v1/worker-gateway/");
            let path = target.strip_prefix(&prefix).unwrap_or(&target).to_string();
            let request = Request { method, path, headers, body };
            self.requests.lock().unwrap().push(request.clone());

            let (status, answer) = self.answer(&request).await;
            let reason = match status {
                200 => "OK",
                401 => "Unauthorized",
                409 => "Conflict",
                _ => "Error",
            };
            let answer = answer.to_string();
            let response = format!(
                "HTTP/1.1 {status} {reason}\r\nContent-Type: application/json\r\nContent-Length: {}\r\n\r\n{answer}",
                answer.len()
            );

            if stream.write_all(response.as_bytes()).await.is_err() {
                return;
            }
        }
    }

    async fn answer(&self, request: &Request) -> (u16, Value) {
        if self.refuse_key || request.headers.get("x-apikey").map(String::as_str) != Some(API_KEY) {
            return (401, json!({"message": "invalid key"}));
        }

        let route = request.path.split('?').next().unwrap_or_default();

        match route {
            "ping" => (200, json!({"accepted": 0})),
            "lease" => {
                let max = request.body["maxJobs"].as_u64().unwrap_or(1) as usize;
                let deadline =
                    Instant::now() + Duration::from_secs(request.body["waitSeconds"].as_u64().unwrap_or(0).min(2));

                loop {
                    let jobs: Vec<Value> = {
                        let mut queue = self.jobs.lock().unwrap();
                        let n = queue.len().min(max);
                        queue.drain(..n).collect()
                    };

                    if !jobs.is_empty() || Instant::now() >= deadline {
                        return (200, json!({"leaseSeconds": *self.lease_seconds.lock().unwrap(), "jobs": jobs}));
                    }

                    tokio::time::sleep(Duration::from_millis(20)).await;
                }
            }
            "renew" => {
                let delay = *self.renew_delay.lock().unwrap();
                tokio::time::sleep(delay).await;

                let ids: Vec<i64> = request.body["leases"]
                    .as_array()
                    .map(|leases| leases.iter().filter_map(|l| l["id"].as_i64()).collect())
                    .unwrap_or_default();
                let lost: Vec<i64> = {
                    let mut lost = self.lost.lock().unwrap();
                    ids.iter().copied().filter(|id| lost.remove(id)).collect()
                };

                (200, json!({"renewed": ids.len() - lost.len(), "lost": lost}))
            }
            "settle" => match self.settle_answers.lock().unwrap().pop_front().unwrap_or(200) {
                200 => (200, json!({"accepted": 1})),
                status => {
                    (status, json!({"message": "The lease is not held. The job has been or will be delivered again."}))
                }
            },
            "cancellations" => {
                let asked: HashSet<String> = request.body["occurrenceIds"]
                    .as_array()
                    .map(|ids| ids.iter().filter_map(|id| id.as_str().map(str::to_lowercase)).collect())
                    .unwrap_or_default();
                let deadline =
                    Instant::now() + Duration::from_secs(request.body["waitSeconds"].as_u64().unwrap_or(0).min(1));

                loop {
                    let hits: Vec<String> = self.cancelled.lock().unwrap().intersection(&asked).cloned().collect();

                    if !hits.is_empty() || Instant::now() >= deadline {
                        return (200, json!({"occurrenceIds": hits}));
                    }

                    tokio::time::sleep(Duration::from_millis(20)).await;
                }
            }
            "register" | "heartbeat" | "status" => (200, json!({"accepted": 1})),
            "logs" => (200, json!({"accepted": request.body["logs"].as_array().map(Vec::len).unwrap_or(0)})),
            _ => (404, json!({"message": "not found"})),
        }
    }

    /// Queues a job and returns its occurrence id and lease id.
    fn push(&self, id: i64, job_name: &str, retry_count: i64) -> (String, String) {
        let occurrence_id = uuid::Uuid::new_v4().to_string();
        let lease_id = self.push_again(id, &occurrence_id, job_name, retry_count);
        (occurrence_id, lease_id)
    }

    /// Queues a message again under a new lease, as the API does once a lease has expired, and
    /// returns the new lease id.
    fn push_again(&self, id: i64, occurrence_id: &str, job_name: &str, retry_count: i64) -> String {
        let lease_id = uuid::Uuid::new_v4().to_string();
        let body = json!({
            "id": uuid::Uuid::new_v4().to_string(),
            "displayName": job_name,
            "jobNameInWorker": job_name,
            "jobData": "{}",
            "executeAt": "2026-01-01T00:00:00Z",
            "version": 1,
        });

        self.jobs.lock().unwrap().push_back(json!({
            "id": id,
            "leaseId": lease_id,
            "occurrenceId": occurrence_id,
            "retryCount": retry_count,
            "redelivered": false,
            "body": body.to_string(),
        }));

        lease_id
    }

    fn requests(&self, route: &str) -> Vec<Request> {
        self.requests.lock().unwrap().iter().filter(|r| r.path.split('?').next() == Some(route)).cloned().collect()
    }

    fn settlements(&self, id: i64) -> Vec<Value> {
        self.requests("settle").into_iter().map(|r| r.body).filter(|b| b["id"] == json!(id)).collect()
    }

    fn statuses(&self, occurrence_id: &str) -> Vec<i64> {
        self.requests("status")
            .into_iter()
            .filter(|r| r.body["occurrenceId"] == json!(occurrence_id))
            .filter_map(|r| r.body["status"].as_i64())
            .collect()
    }
}

/// A TCP port that counts connection attempts, standing in for RabbitMQ or Redis.
async fn counting_listener() -> (u16, Arc<AtomicUsize>) {
    let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let port = listener.local_addr().unwrap().port();
    let count = Arc::new(AtomicUsize::new(0));
    let counter = count.clone();

    tokio::spawn(async move {
        while let Ok((stream, _)) = listener.accept().await {
            counter.fetch_add(1, Ordering::SeqCst);
            drop(stream);
        }
    });

    (port, count)
}

struct Running {
    stop: Option<tokio::sync::oneshot::Sender<()>>,
    run: tokio::task::JoinHandle<Result<(), WorkerError>>,
}

impl Running {
    async fn stop(mut self) -> Result<(), WorkerError> {
        let _ = self.stop.take().unwrap().send(());
        tokio::time::timeout(Duration::from_secs(20), self.run).await.expect("the worker stops").unwrap()
    }
}

fn options(url: &str, rabbit_port: u16, redis_port: u16) -> WorkerOptions {
    WorkerOptions {
        transport: Transport::Http,
        http: HttpOptions {
            base_url: url.to_string(),
            api_key: API_KEY.to_string(),
            lease_wait: Duration::from_secs(1),
            ..Default::default()
        },
        // Neither must be connected to in http mode.
        rabbitmq_url: format!("amqp://guest:guest@127.0.0.1:{rabbit_port}/"),
        redis_url: Some(format!("redis://127.0.0.1:{redis_port}")),
        max_parallel_jobs: 4,
        heartbeat_interval: Duration::from_secs(1),
        startup_timeout: Duration::from_secs(10),
        shutdown_timeout: Duration::from_secs(5),
        ..WorkerOptions::new(WORKER_ID)
    }
}

fn start(options: WorkerOptions, register: impl FnOnce(&mut Worker)) -> Running {
    let mut worker = Worker::new(options).unwrap();
    register(&mut worker);

    let (stop, stopped) = tokio::sync::oneshot::channel::<()>();
    let run = tokio::spawn(worker.run(async move {
        let _ = stopped.await;
    }));

    Running { stop: Some(stop), run }
}

async fn wait_for(what: &str, timeout: Duration, mut done: impl FnMut() -> bool) {
    let deadline = Instant::now() + timeout;

    while !done() {
        assert!(Instant::now() < deadline, "timed out waiting for {what}");
        tokio::time::sleep(Duration::from_millis(20)).await;
    }
}

fn handler<F, Fut>(f: F) -> impl Fn(JobContext) -> Fut + Send + Sync + 'static
where
    F: Fn(JobContext) -> Fut + Send + Sync + 'static,
    Fut: Future<Output = Result<Value, JobError>> + Send + 'static,
{
    f
}

#[tokio::test(flavor = "multi_thread", worker_threads = 4)]
async fn leases_processes_and_acks_a_job() {
    let (gateway, url) = Gateway::start(false).await;
    let (rabbit_port, rabbit) = counting_listener().await;
    let (redis_port, redis) = counting_listener().await;

    let worker = start(options(&url, rabbit_port, redis_port), |w| {
        w.handle(
            "SdkHttpJob",
            handler(|ctx: JobContext| async move {
                ctx.info("hello over http");
                Ok(json!({"ok": true, "language": "rust"}))
            }),
        )
        .unwrap();
    });

    let (occurrence_id, lease_id) = gateway.push(41, "SdkHttpJob", 0);

    wait_for("the ack", Duration::from_secs(15), || !gateway.settlements(41).is_empty()).await;
    wait_for("the logs", Duration::from_secs(5), || !gateway.requests("logs").is_empty()).await;

    let settlements = gateway.settlements(41);
    assert_eq!(settlements.len(), 1, "{settlements:?}");
    assert_eq!(settlements[0]["settlement"], 0);
    assert_eq!(settlements[0]["leaseId"], json!(lease_id));
    assert_eq!(settlements[0]["workerId"], WORKER_ID);

    let statuses = gateway.statuses(&occurrence_id);
    assert_eq!(statuses.first(), Some(&1), "{statuses:?}");
    assert_eq!(statuses.last(), Some(&2), "{statuses:?}");

    let completed = gateway.requests("status").into_iter().find(|r| r.body["status"] == 2).expect("a Completed status");
    assert_eq!(completed.body["result"], json!({"ok": true, "language": "rust"}).to_string());

    let logs = gateway.requests("logs");
    assert!(logs.iter().all(|r| r.path == format!("logs?workerId={WORKER_ID}")), "{logs:?}");
    assert!(logs
        .iter()
        .flat_map(|r| r.body["logs"].as_array().cloned().unwrap_or_default())
        .any(|l| l["log"]["message"] == "hello over http" && l["occurrenceId"] == json!(occurrence_id)));

    let register = gateway.requests("register");
    assert_eq!(register.len(), 1);
    assert_eq!(register[0].body["workerId"], WORKER_ID);
    assert_eq!(register[0].body["jobTypes"], json!(["SdkHttpJob"]));

    let lease = &gateway.requests("lease")[0];
    assert_eq!(lease.body["workerId"], WORKER_ID);
    // The lease holder, which the API fences settlements and status updates by.
    assert!(lease.body["instanceId"].as_str().is_some_and(|id| !id.is_empty()), "{:?}", lease.body);
    assert_eq!(lease.body["instanceId"], register[0].body["instanceId"]);
    assert_eq!(lease.body["waitSeconds"], 1);
    assert!(lease.body["maxJobs"].as_u64().unwrap() >= 1);

    worker.stop().await.unwrap();

    // The API key is sent with every request.
    let requests = gateway.requests.lock().unwrap().clone();
    assert!(requests.iter().all(|r| r.headers.get("x-apikey").map(String::as_str) == Some(API_KEY)));
    assert!(requests.iter().any(|r| r.path == "ping" && r.method == "GET"));

    let last_heartbeat = gateway.requests("heartbeat").pop().expect("a heartbeat");
    assert_eq!(last_heartbeat.body["isStopping"], true);

    assert_eq!(rabbit.load(Ordering::SeqCst), 0, "connected to RabbitMQ in http mode");
    assert_eq!(redis.load(Ordering::SeqCst), 0, "connected to Redis in http mode");
}

#[tokio::test(flavor = "multi_thread", worker_threads = 4)]
async fn failing_job_is_settled_as_retry_with_backoff() {
    let (gateway, url) = Gateway::start(false).await;
    let (rabbit_port, _) = counting_listener().await;
    let (redis_port, _) = counting_listener().await;

    let worker = start(options(&url, rabbit_port, redis_port), |w| {
        w.handle_with(
            "FlakyJob",
            JobOptions::new().max_retries(3).base_retry_delay(Duration::from_secs(4)),
            handler(|_ctx: JobContext| async move { Err(JobError::new("boom")) }),
        )
        .unwrap();
    });

    // The second attempt fails: the third waits 4 s * 2^1.
    gateway.push(7, "FlakyJob", 1);

    wait_for("the retry", Duration::from_secs(15), || !gateway.settlements(7).is_empty()).await;
    tokio::time::sleep(Duration::from_millis(300)).await;

    let settlements = gateway.settlements(7);
    assert_eq!(settlements.len(), 1, "settled once: {settlements:?}");
    assert_eq!(settlements[0]["settlement"], 2);
    assert_eq!(settlements[0]["retryCount"], 2);
    assert_eq!(settlements[0]["maxRetries"], 3);
    assert_eq!(settlements[0]["delaySeconds"], 8);

    worker.stop().await.unwrap();
}

#[tokio::test(flavor = "multi_thread", worker_threads = 4)]
async fn permanent_and_exhausted_failures_are_dead_lettered() {
    let (gateway, url) = Gateway::start(false).await;
    let (rabbit_port, _) = counting_listener().await;
    let (redis_port, _) = counting_listener().await;

    let worker = start(options(&url, rabbit_port, redis_port), |w| {
        w.handle("BrokenJob", handler(|_ctx: JobContext| async move { Err(JobError::permanent("bad input")) }))
            .unwrap();
        w.handle_with(
            "FlakyJob",
            JobOptions::new().max_retries(2),
            handler(|_ctx: JobContext| async move { Err(JobError::new("still failing")) }),
        )
        .unwrap();
    });

    let (occurrence_id, _) = gateway.push(1, "BrokenJob", 0);
    gateway.push(2, "FlakyJob", 2);

    wait_for("both dead letters", Duration::from_secs(15), || {
        !gateway.settlements(1).is_empty() && !gateway.settlements(2).is_empty()
    })
    .await;

    let permanent = &gateway.settlements(1)[0];
    assert_eq!(permanent["settlement"], 3);
    assert_eq!(permanent["maxRetries"], 0);
    assert_eq!(permanent["status"], 3);
    assert!(permanent["exception"].as_str().unwrap().starts_with("[PERMANENT FAILURE] "), "{permanent}");
    assert!(permanent["exception"].as_str().unwrap().contains("bad input"), "{permanent}");
    assert_eq!(gateway.statuses(&occurrence_id).last(), Some(&3));

    let exhausted = &gateway.settlements(2)[0];
    assert_eq!(exhausted["settlement"], 3);
    assert_eq!(exhausted["retryCount"], 2);
    assert_eq!(exhausted["maxRetries"], 2);
    assert!(exhausted["exception"].as_str().unwrap().contains("Max retries (2) exceeded"), "{exhausted}");

    tokio::time::sleep(Duration::from_millis(300)).await;
    assert_eq!(gateway.settlements(1).len(), 1);
    assert_eq!(gateway.settlements(2).len(), 1);

    worker.stop().await.unwrap();
}

#[tokio::test(flavor = "multi_thread", worker_threads = 4)]
async fn conflict_on_settle_does_not_stop_the_worker() {
    let (gateway, url) = Gateway::start(false).await;
    let (rabbit_port, _) = counting_listener().await;
    let (redis_port, _) = counting_listener().await;

    gateway.settle_answers.lock().unwrap().push_back(409);

    let worker = start(options(&url, rabbit_port, redis_port), |w| {
        w.handle("QuickJob", handler(|_ctx: JobContext| async move { Ok(json!("done")) })).unwrap();
    });

    gateway.push(10, "QuickJob", 0);
    wait_for("the refused ack", Duration::from_secs(15), || !gateway.settlements(10).is_empty()).await;

    gateway.push(11, "QuickJob", 0);
    wait_for("the next ack", Duration::from_secs(15), || !gateway.settlements(11).is_empty()).await;

    // A 409 is not retried: the lease is gone.
    assert_eq!(gateway.settlements(10).len(), 1);
    assert!(!worker.run.is_finished());

    worker.stop().await.unwrap();
}

#[tokio::test(flavor = "multi_thread", worker_threads = 4)]
async fn cancellation_from_the_gateway_stops_a_running_job() {
    let (gateway, url) = Gateway::start(false).await;
    let (rabbit_port, _) = counting_listener().await;
    let (redis_port, _) = counting_listener().await;

    let worker = start(options(&url, rabbit_port, redis_port), |w| {
        w.handle(
            "LongJob",
            handler(|ctx: JobContext| async move {
                ctx.cancelled().await;
                Err(JobError::new("stopped"))
            }),
        )
        .unwrap();
    });

    let (occurrence_id, _) = gateway.push(20, "LongJob", 0);

    wait_for("the job to run", Duration::from_secs(15), || gateway.statuses(&occurrence_id).contains(&1)).await;
    wait_for("the job in a cancellation poll", Duration::from_secs(10), || {
        gateway.requests("cancellations").iter().any(|r| {
            r.body["occurrenceIds"].as_array().is_some_and(|ids| ids.iter().any(|id| id == &json!(occurrence_id)))
        })
    })
    .await;

    gateway.cancelled.lock().unwrap().insert(occurrence_id.clone());

    wait_for("the settlement", Duration::from_secs(10), || !gateway.settlements(20).is_empty()).await;

    assert_eq!(gateway.statuses(&occurrence_id).last(), Some(&4));
    assert_eq!(gateway.settlements(20)[0]["settlement"], 0);

    worker.stop().await.unwrap();
}

#[tokio::test(flavor = "multi_thread", worker_threads = 4)]
async fn renews_leases_and_requeues_jobs_on_shutdown() {
    let (gateway, url) = Gateway::start(false).await;
    let (rabbit_port, _) = counting_listener().await;
    let (redis_port, _) = counting_listener().await;

    *gateway.lease_seconds.lock().unwrap() = 3;

    let mut options = options(&url, rabbit_port, redis_port);
    options.shutdown_timeout = Duration::from_millis(300);

    let worker = start(options, |w| {
        w.handle(
            "SleepyJob",
            handler(|_ctx: JobContext| async move {
                tokio::time::sleep(Duration::from_secs(60)).await;
                Ok(Value::Null)
            }),
        )
        .unwrap();
    });

    let (_, lease_id) = gateway.push(30, "SleepyJob", 0);

    // A third of the 3 s lease.
    wait_for("a renewal", Duration::from_secs(15), || {
        gateway
            .requests("renew")
            .iter()
            .any(|r| r.body["leases"].as_array().is_some_and(|l| l.contains(&json!({"id": 30, "leaseId": lease_id}))))
    })
    .await;

    worker.stop().await.unwrap();

    let settlements = gateway.settlements(30);
    assert_eq!(settlements.len(), 1, "{settlements:?}");
    assert_eq!(settlements[0]["settlement"], 1, "requeued on shutdown");
}

#[tokio::test(flavor = "multi_thread", worker_threads = 4)]
async fn job_types_at_their_limit_are_excluded_and_extra_jobs_requeued() {
    let (gateway, url) = Gateway::start(false).await;
    let (rabbit_port, _) = counting_listener().await;
    let (redis_port, _) = counting_listener().await;

    // Both jobs are queued before the first lease, so they arrive in one answer.
    gateway.push(50, "SingleJob", 0);
    gateway.push(51, "SingleJob", 0);

    let worker = start(options(&url, rabbit_port, redis_port), |w| {
        w.handle_with(
            "SingleJob",
            JobOptions::new().max_parallel_jobs(1),
            handler(|_ctx: JobContext| async move {
                tokio::time::sleep(Duration::from_millis(1500)).await;
                Ok(Value::Null)
            }),
        )
        .unwrap();
    });

    wait_for("the extra job given back", Duration::from_secs(15), || !gateway.settlements(51).is_empty()).await;
    assert_eq!(gateway.settlements(51)[0]["settlement"], 1);

    wait_for("a lease that leaves the type out", Duration::from_secs(5), || {
        gateway.requests("lease").iter().any(|r| r.body["excludedJobTypes"] == json!(["SingleJob"]))
    })
    .await;

    wait_for("the first job", Duration::from_secs(10), || !gateway.settlements(50).is_empty()).await;
    assert_eq!(gateway.settlements(50)[0]["settlement"], 0);

    worker.stop().await.unwrap();
}

#[tokio::test(flavor = "multi_thread", worker_threads = 4)]
async fn refused_key_fails_the_start() {
    let (_gateway, url) = Gateway::start(true).await;
    let (rabbit_port, _) = counting_listener().await;
    let (redis_port, _) = counting_listener().await;

    let worker = start(options(&url, rabbit_port, redis_port), |w| {
        w.handle("AnyJob", handler(|_ctx: JobContext| async move { Ok(Value::Null) })).unwrap();
    });

    let result = tokio::time::timeout(Duration::from_secs(5), worker.run).await.expect("fails at once").unwrap();
    let error = result.expect_err("a refused key fails the start").to_string();
    assert!(error.contains("refused the API key"), "{error}");
    assert!(!error.contains(API_KEY), "the key must not appear in errors: {error}");
}

// The API delivers a message again once its lease expired (for example while its database was
// away); the attempt still running here takes over the new lease instead of running twice.
#[tokio::test(flavor = "multi_thread", worker_threads = 4)]
async fn redelivery_of_a_running_job_takes_over_its_lease() {
    let (gateway, url) = Gateway::start(false).await;
    let (rabbit_port, _) = counting_listener().await;
    let (redis_port, _) = counting_listener().await;
    let runs = Arc::new(AtomicUsize::new(0));

    let counter = runs.clone();
    let worker = start(options(&url, rabbit_port, redis_port), move |w| {
        let counter = counter.clone();
        w.handle(
            "SlowJob",
            handler(move |_ctx: JobContext| {
                let counter = counter.clone();
                async move {
                    counter.fetch_add(1, Ordering::SeqCst);
                    tokio::time::sleep(Duration::from_millis(2500)).await;
                    Ok(json!("done"))
                }
            }),
        )
        .unwrap();
    });

    let (occurrence_id, _) = gateway.push(60, "SlowJob", 0);
    wait_for("the job to run", Duration::from_secs(15), || gateway.statuses(&occurrence_id).contains(&1)).await;

    let new_lease = gateway.push_again(60, &occurrence_id, "SlowJob", 0);
    wait_for("the redelivery to be leased", Duration::from_secs(5), || gateway.jobs.lock().unwrap().is_empty()).await;

    wait_for("the ack", Duration::from_secs(15), || !gateway.settlements(60).is_empty()).await;
    tokio::time::sleep(Duration::from_millis(500)).await;

    assert_eq!(runs.load(Ordering::SeqCst), 1, "the body ran twice");
    let settlements = gateway.settlements(60);
    assert_eq!(settlements.len(), 1, "{settlements:?}");
    assert_eq!(settlements[0]["settlement"], 0);
    assert_eq!(settlements[0]["leaseId"], json!(new_lease), "settled with the old lease");

    worker.stop().await.unwrap();
}

// Another instance took over the lease: the run here is cancelled and neither reports nor settles.
#[tokio::test(flavor = "multi_thread", worker_threads = 4)]
async fn lost_lease_cancels_the_run_without_settling() {
    let (gateway, url) = Gateway::start(false).await;
    let (rabbit_port, _) = counting_listener().await;
    let (redis_port, _) = counting_listener().await;

    // Renewals every second.
    *gateway.lease_seconds.lock().unwrap() = 3;

    let stopped = Arc::new(Mutex::new(None));
    let reason = stopped.clone();

    let worker = start(options(&url, rabbit_port, redis_port), move |w| {
        let reason = reason.clone();
        w.handle(
            "LongJob",
            handler(move |ctx: JobContext| {
                let reason = reason.clone();
                async move {
                    ctx.cancelled().await;
                    *reason.lock().unwrap() = ctx.abort_reason().map(|r| r.to_string());
                    Err(JobError::new("stopped"))
                }
            }),
        )
        .unwrap();
    });

    let (occurrence_id, _) = gateway.push(70, "LongJob", 0);
    wait_for("the job to run", Duration::from_secs(15), || gateway.statuses(&occurrence_id).contains(&1)).await;

    gateway.lost.lock().unwrap().insert(70);

    wait_for("the run to be cancelled", Duration::from_secs(10), || stopped.lock().unwrap().is_some()).await;
    let reason = stopped.lock().unwrap().clone().unwrap();
    assert!(reason.contains("another instance"), "{reason}");
    let renewals = gateway.requests("renew").len();

    // Long enough for a final status, a settlement and another renewal.
    tokio::time::sleep(Duration::from_millis(1500)).await;

    assert!(gateway.settlements(70).is_empty(), "{:?}", gateway.settlements(70));
    let statuses = gateway.statuses(&occurrence_id);
    assert!(statuses.iter().all(|s| *s == 1), "a final status was sent: {statuses:?}");
    assert!(
        gateway
            .requests("renew")
            .iter()
            .skip(renewals)
            .all(|r| r.body["leases"].as_array().is_some_and(|l| l.iter().all(|l| l["id"] != 70))),
        "the lost lease is still renewed"
    );

    worker.stop().await.unwrap();
}

// A renewal reports the old lease lost after a redelivery gave the running attempt a new one: the run
// carries on under the new lease.
#[tokio::test(flavor = "multi_thread", worker_threads = 4)]
async fn lost_lease_that_was_replaced_does_not_cancel() {
    let (gateway, url) = Gateway::start(false).await;
    let (rabbit_port, _) = counting_listener().await;
    let (redis_port, _) = counting_listener().await;

    *gateway.lease_seconds.lock().unwrap() = 3;

    let runs = Arc::new(AtomicUsize::new(0));
    let counter = runs.clone();

    let worker = start(options(&url, rabbit_port, redis_port), move |w| {
        let counter = counter.clone();
        w.handle(
            "SlowJob",
            handler(move |ctx: JobContext| {
                let counter = counter.clone();
                async move {
                    counter.fetch_add(1, Ordering::SeqCst);
                    tokio::select! {
                        _ = ctx.cancelled() => Err(JobError::new("cancelled")),
                        _ = tokio::time::sleep(Duration::from_millis(4000)) => Ok(json!("done")),
                    }
                }
            }),
        )
        .unwrap();
    });

    let (occurrence_id, old_lease) = gateway.push(80, "SlowJob", 0);
    wait_for("the job to run", Duration::from_secs(15), || gateway.statuses(&occurrence_id).contains(&1)).await;

    // The next renewal, still carrying the old lease, answers late and reports it lost; meanwhile the
    // message is delivered again under a new lease.
    *gateway.renew_delay.lock().unwrap() = Duration::from_millis(1500);
    gateway.lost.lock().unwrap().insert(80);
    let renewals = gateway.requests("renew").len();

    wait_for("a renewal of the old lease", Duration::from_secs(5), || {
        gateway
            .requests("renew")
            .iter()
            .skip(renewals)
            .any(|r| r.body["leases"].as_array().is_some_and(|l| l.contains(&json!({"id": 80, "leaseId": old_lease}))))
    })
    .await;

    let new_lease = gateway.push_again(80, &occurrence_id, "SlowJob", 0);
    wait_for("the redelivery to be leased", Duration::from_secs(5), || gateway.jobs.lock().unwrap().is_empty()).await;
    wait_for("the lost answer", Duration::from_secs(5), || gateway.lost.lock().unwrap().is_empty()).await;
    *gateway.renew_delay.lock().unwrap() = Duration::ZERO;

    wait_for("the ack", Duration::from_secs(10), || !gateway.settlements(80).is_empty()).await;

    assert_eq!(runs.load(Ordering::SeqCst), 1);
    let settlements = gateway.settlements(80);
    assert_eq!(settlements.len(), 1, "{settlements:?}");
    assert_eq!(settlements[0]["settlement"], 0);
    assert_eq!(settlements[0]["leaseId"], json!(new_lease));
    assert_eq!(gateway.statuses(&occurrence_id).last(), Some(&2));

    worker.stop().await.unwrap();
}
