//! Runs a worker on the API's worker gateway. One long poll leases jobs within the instance's free
//! capacity, leaving out job types at their own limit; leases are renewed while their jobs run and
//! settled when they end. A worker that dies stops renewing, and the API delivers its jobs again.
//! A retry waits in the API, so a failed job holds no slot meanwhile.

use super::*;
use crate::broker::{BoxFuture, DeadLetter, Delivery, HeaderValue, PublishOptions, Publisher, RetryRequest, Settler};
use crate::cancellation::sleep_or_stop;
use crate::error::WorkerError;
use crate::options::ResolvedOptions;
use crate::processor::{Processor, Registered};
use std::collections::HashMap;
use std::sync::atomic::{AtomicBool, AtomicI64, Ordering};
use std::sync::{Mutex, OnceLock, Weak};
use std::time::Instant;
use tokio::sync::Notify;
use tokio_util::sync::CancellationToken;

/// Most jobs asked for in one request.
const MAX_JOBS_PER_REQUEST: usize = 20;
/// Most leases in one renewal.
const MAX_LEASES_PER_RENEWAL: usize = 500;
/// Most occurrences in one request for cancellations.
const MAX_CANCELLATION_IDS: usize = 1000;
const CANCELLATION_WAIT_SECONDS: u64 = 20;
const ERROR_DELAY: Duration = Duration::from_secs(5);
/// An empty answer faster than this (the API answers at once while it shuts down) is followed by a pause.
const MINIMUM_POLL_TIME: Duration = Duration::from_secs(1);
const RENEWAL_STEP: Duration = Duration::from_millis(250);

pub(crate) struct HttpTransport {
    me: Weak<HttpTransport>,
    opts: Arc<ResolvedOptions>,
    client: GatewayClient,
    /// Job types by lowercased name: the name, its limit on this instance and its queue.
    job_types: HashMap<String, (String, usize, String)>,
    state: Mutex<State>,
    /// Signalled when a job finishes and frees a slot.
    freed: Notify,
    lease_seconds: AtomicI64,
    processor: OnceLock<Weak<Processor>>,
    registration: OnceLock<Vec<u8>>,
    registering: AtomicBool,
    stop_leasing: CancellationToken,
    stop_renewing: CancellationToken,
    tasks: Mutex<Vec<tokio::task::JoinHandle<()>>>,
    lease_task: Mutex<Option<tokio::task::JoinHandle<()>>>,
}

#[derive(Default)]
struct State {
    /// Leased jobs that have not finished, each holding an instance slot.
    running: usize,
    /// Running jobs by lowercased job type.
    per_type: HashMap<String, usize>,
    /// Leases to renew, by message id.
    held: HashMap<i64, Held>,
}

/// The lease of a job running here.
struct Held {
    /// The current lease id. A delivery of the same message while it runs here replaces it, so
    /// renewals and the settlement use the new lease.
    lease_id: Arc<Mutex<String>>,
    /// Set once the job is settled; nothing renews or settles it after that.
    settled: Arc<AtomicBool>,
    occurrence_id: String,
}

impl HttpTransport {
    pub fn new(opts: Arc<ResolvedOptions>, jobs: &[Arc<Registered>]) -> Result<Arc<Self>, WorkerError> {
        let cfg = opts.http.as_ref().expect("the HTTP transport needs HTTP options");
        let client = GatewayClient::new(cfg, &opts.worker_id, &opts.instance_id).map_err(WorkerError::Config)?;

        let job_types = jobs
            .iter()
            .map(|r| (r.job.name.to_lowercase(), (r.job.name.clone(), r.job.max_parallel_jobs, r.job.queue.clone())))
            .collect();

        Ok(Arc::new_cyclic(|me| Self {
            me: me.clone(),
            opts,
            client,
            job_types,
            state: Mutex::new(State::default()),
            freed: Notify::new(),
            lease_seconds: AtomicI64::new(60),
            processor: OnceLock::new(),
            registration: OnceLock::new(),
            registering: AtomicBool::new(false),
            stop_leasing: CancellationToken::new(),
            stop_renewing: CancellationToken::new(),
            tasks: Mutex::new(Vec::new()),
            lease_task: Mutex::new(None),
        }))
    }

    pub fn set_processor(&self, processor: &Arc<Processor>) {
        let _ = self.processor.set(Arc::downgrade(processor));
    }

    fn processor(&self) -> Option<Arc<Processor>> {
        self.processor.get().and_then(Weak::upgrade)
    }

    /// Waits until the gateway answers and accepts the key. Gives up at `deadline`, or at once
    /// when the key is refused.
    pub async fn connect(&self, deadline: tokio::time::Instant) -> Result<(), WorkerError> {
        let mut attempt: u64 = 0;

        loop {
            attempt += 1;

            let error = match tokio::time::timeout_at(deadline, self.client.ping()).await {
                Ok(Ok(())) => {
                    tracing::info!(url = %self.client.base(), "worker gateway connection validated");
                    return Ok(());
                }
                Ok(Err(error)) if error.is(StatusCode::UNAUTHORIZED) || error.is(StatusCode::FORBIDDEN) => {
                    // Waiting does not make a key valid.
                    return Err(WorkerError::Config(format!(
                        "the worker gateway at {} refused the API key: {error}",
                        self.client.base()
                    )));
                }
                Ok(Err(error)) => error.to_string(),
                Err(_) => "timed out".to_string(),
            };

            let delay = Duration::from_secs((2 * attempt).min(10));

            if tokio::time::Instant::now() + delay >= deadline {
                return Err(WorkerError::Connection(format!(
                    "could not reach the worker gateway at {} within {:?}: {error}",
                    self.client.base(),
                    self.opts.startup_timeout
                )));
            }

            tracing::warn!(url = %self.client.base(), %error, attempt, "worker gateway not ready; trying again");
            tokio::time::sleep(delay).await;
        }
    }

    /// Registers the instance, which declares its queue in the API. Repeated on every start.
    pub async fn register(&self, registration: Vec<u8>, deadline: tokio::time::Instant) -> Result<(), WorkerError> {
        let _ = self.registration.set(registration.clone());

        loop {
            let error = match tokio::time::timeout_at(
                deadline,
                self.client.publish(QUEUE_WORKER_REGISTRATION, registration.clone()),
            )
            .await
            {
                Ok(Ok(())) => return Ok(()),
                Ok(Err(error)) if error.status.is_some_and(|s| s < 500 && s != 429) => {
                    return Err(WorkerError::Config(format!("registering with the worker gateway: {error}")));
                }
                Ok(Err(error)) => error.to_string(),
                Err(_) => "timed out".to_string(),
            };

            if tokio::time::Instant::now() + ERROR_DELAY >= deadline {
                return Err(WorkerError::Connection(format!("registering with the worker gateway: {error}")));
            }

            tracing::warn!(%error, "could not register with the worker gateway; trying again");
            tokio::time::sleep(ERROR_DELAY).await;
        }
    }

    /// Starts leasing jobs, renewing leases and asking for cancellations. The cancellation poll
    /// runs until `stop_background` is cancelled.
    pub fn consume(&self, stop_background: CancellationToken) {
        let this = self.me.upgrade().expect("the transport is alive");

        *self.lease_task.lock().unwrap() = Some(tokio::spawn(this.clone().lease_loop()));

        let mut tasks = self.tasks.lock().unwrap();
        tasks.push(tokio::spawn(this.clone().renew_loop()));
        tasks.push(tokio::spawn(this.cancellation_loop(stop_background)));

        tracing::info!(
            url = %self.client.base(),
            max_parallel_jobs = self.opts.max_parallel_jobs,
            "leasing jobs over HTTP"
        );
    }

    /// Stops leasing jobs. Running jobs carry on, and their leases are renewed until `close`.
    pub async fn stop_consuming(&self) {
        self.stop_leasing.cancel();

        let task = self.lease_task.lock().unwrap().take();

        if let Some(task) = task {
            let _ = task.await;
        }
    }

    /// Stops renewing leases and asking for cancellations. Jobs still holding a lease are
    /// delivered again once it expires.
    pub async fn close(&self) {
        let held = self.state.lock().unwrap().running;

        if held > 0 {
            tracing::warn!(jobs = held, "stopping with jobs still running; the API delivers them again");
        }

        self.stop_renewing.cancel();

        let tasks = std::mem::take(&mut *self.tasks.lock().unwrap());

        for task in tasks {
            task.abort();
            let _ = task.await;
        }
    }

    async fn lease_loop(self: Arc<Self>) {
        let stop = self.stop_leasing.clone();
        let max = self.opts.max_parallel_jobs;

        while !stop.is_cancelled() {
            let free = loop {
                let freed = self.freed.notified();
                let running = self.state.lock().unwrap().running;

                if running < max {
                    break max - running;
                }

                tokio::select! {
                    _ = stop.cancelled() => return,
                    _ = freed => {}
                }
            };

            let started = Instant::now();
            let excluded = self.full_job_types();

            let leased = tokio::select! {
                _ = stop.cancelled() => return,
                leased = self.client.lease(free.min(MAX_JOBS_PER_REQUEST), excluded) => leased,
            };

            match leased {
                Ok(response) => {
                    if response.lease_seconds > 0 {
                        self.lease_seconds.store(response.lease_seconds, Ordering::SeqCst);
                    }

                    let empty = response.jobs.is_empty();

                    for job in response.jobs {
                        self.start(job);
                    }

                    if empty && started.elapsed() < MINIMUM_POLL_TIME && sleep_or_stop(MINIMUM_POLL_TIME, &stop).await {
                        return;
                    }
                }
                Err(error) => {
                    tracing::warn!(%error, delay = ?ERROR_DELAY, "could not lease jobs; trying again");

                    if sleep_or_stop(ERROR_DELAY, &stop).await {
                        return;
                    }
                }
            }
        }
    }

    /// Job types whose limit on this instance is reached, which the next lease leaves out.
    fn full_job_types(&self) -> Vec<String> {
        let st = self.state.lock().unwrap();

        self.job_types
            .iter()
            .filter(|(key, (_, limit, _))| st.per_type.get(*key).copied().unwrap_or(0) >= *limit)
            .map(|(_, (name, _, _))| name.clone())
            .collect()
    }

    /// Runs a leased job through the processor, like a broker delivery.
    fn start(&self, job: LeasedJob) {
        let Some(this) = self.me.upgrade() else { return };
        let Some(processor) = self.processor() else { return };

        let body = job.body.clone().unwrap_or_default().into_bytes();
        let job_type = job_type_of(&body).map(|t| t.to_lowercase());
        let settled = Arc::new(AtomicBool::new(false));
        let lease_id = Arc::new(Mutex::new(job.lease_id.clone()));

        // A job type that arrived more often than it may run is given back; the next lease leaves it out.
        let counted_type = {
            let mut st = self.state.lock().unwrap();

            // The API delivers a message again once its lease expired, for example while its database was
            // away. The run still going here takes over the new lease instead of a second run starting.
            if let Some(held) = st.held.get(&job.id).filter(|h| !h.settled.load(Ordering::SeqCst)) {
                *held.lease_id.lock().unwrap() = job.lease_id.clone();
                tracing::warn!(
                    message = job.id,
                    occurrence = %job.occurrence_id,
                    "the API delivered a job again that still runs here; the running attempt takes over the new lease"
                );
                return;
            }

            st.running += 1;
            st.held.insert(
                job.id,
                Held { lease_id: lease_id.clone(), settled: settled.clone(), occurrence_id: job.occurrence_id.clone() },
            );

            match job_type.as_ref().and_then(|t| self.job_types.get(t).map(|(_, limit, _)| (t, *limit))) {
                Some((t, limit)) => {
                    let count = st.per_type.entry(t.clone()).or_default();

                    if *count >= limit {
                        Err(())
                    } else {
                        *count += 1;
                        Ok(Some(t.clone()))
                    }
                }
                None => Ok(None),
            }
        };

        let settler = HttpSettler {
            transport: this.clone(),
            id: job.id,
            lease_id,
            retry_count: job.retry_count.clamp(0, u32::MAX as i64) as u32,
            settled: settled.clone(),
        };

        let Ok(counted_type) = counted_type else {
            tokio::spawn(async move {
                let _ = settler.nack(true).await;
                this.release(job.id, &settled, None);
            });
            return;
        };

        let queue = job_type
            .as_ref()
            .and_then(|t| self.job_types.get(t))
            .map(|(_, _, queue)| queue.clone())
            .unwrap_or_else(|| "worker-gateway".to_string());

        let mut headers = HashMap::new();
        headers.insert("OccurrenceId".to_string(), HeaderValue::Str(job.occurrence_id.clone()));
        headers.insert("x-retry-count".to_string(), HeaderValue::Int(job.retry_count));

        let delivery = Delivery {
            body,
            headers,
            correlation_id: Some(job.occurrence_id.clone()),
            redelivered: job.redelivered,
            settler: Box::new(settler),
        };

        tokio::spawn(async move {
            processor.handle(delivery, queue).await;
            this.release(job.id, &settled, counted_type);
        });
    }

    /// Frees the slots of a finished job and stops renewing its lease. `settled` tells this run's
    /// lease from that of a later delivery of the same message.
    fn release(&self, id: i64, settled: &Arc<AtomicBool>, job_type: Option<String>) {
        {
            let mut st = self.state.lock().unwrap();
            st.running = st.running.saturating_sub(1);

            if st.held.get(&id).is_some_and(|h| Arc::ptr_eq(&h.settled, settled)) {
                st.held.remove(&id);
            }

            if let Some(count) = job_type.and_then(|t| st.per_type.get_mut(&t)) {
                *count = count.saturating_sub(1);
            }
        }

        self.freed.notify_waiters();
    }

    /// Renews held leases every third of the lease time, in short steps: the lease time is only
    /// known from the first answer on and may be much shorter than assumed.
    async fn renew_loop(self: Arc<Self>) {
        let stop = self.stop_renewing.clone();
        let mut last_renewal = Instant::now();

        loop {
            if sleep_or_stop(RENEWAL_STEP, &stop).await {
                return;
            }

            let held: Vec<Lease> = {
                let st = self.state.lock().unwrap();
                st.held
                    .iter()
                    .filter(|(_, h)| !h.settled.load(Ordering::SeqCst))
                    .map(|(id, h)| Lease { id: *id, lease_id: h.lease_id.lock().unwrap().clone() })
                    .collect()
            };

            let interval = Duration::from_secs_f64(self.lease_seconds.load(Ordering::SeqCst).max(1) as f64 / 3.0);

            if held.is_empty() {
                last_renewal = Instant::now();
                continue;
            }

            if last_renewal.elapsed() < interval {
                continue;
            }

            last_renewal = Instant::now();

            for chunk in held.chunks(MAX_LEASES_PER_RENEWAL) {
                let renewed = tokio::select! {
                    _ = stop.cancelled() => return,
                    renewed = self.client.renew(chunk) => renewed,
                };

                match renewed {
                    Ok(response) => {
                        if !response.lost.is_empty() {
                            self.lose_leases(chunk, &response.lost);
                            continue;
                        }

                        // An API without lease fencing only says how many leases it renewed.
                        let still_held = {
                            let st = self.state.lock().unwrap();
                            chunk
                                .iter()
                                .filter(|l| st.held.get(&l.id).is_some_and(|h| !h.settled.load(Ordering::SeqCst)))
                                .count()
                        };

                        if response.renewed < still_held {
                            tracing::warn!("lost the lease of a running job; the API delivers it again");
                        }
                    }
                    Err(error) if error.is(StatusCode::CONFLICT) => {
                        // The leases are gone: the jobs are delivered again, so stop renewing them.
                        tracing::warn!(%error, "the API no longer holds these leases; it delivers the jobs again");
                        let mut st = self.state.lock().unwrap();

                        for lease in chunk {
                            st.held.remove(&lease.id);
                        }
                    }
                    Err(error) => tracing::warn!(%error, "could not renew leases"),
                }
            }
        }
    }

    /// Stops the runs whose lease the API says is lost: another instance took the job over, so this
    /// run must neither renew nor settle it, and runs no further. A lease replaced by a redelivery
    /// since `sent` was sent is not lost.
    fn lose_leases(&self, sent: &[Lease], lost: &[i64]) {
        let stopped: Vec<(i64, String)> = {
            let st = self.state.lock().unwrap();

            lost.iter()
                .filter_map(|id| {
                    let sent = sent.iter().find(|l| l.id == *id)?;
                    let held = st.held.get(id)?;

                    if held.settled.load(Ordering::SeqCst) || *held.lease_id.lock().unwrap() != sent.lease_id {
                        return None;
                    }

                    held.settled.store(true, Ordering::SeqCst);
                    Some((*id, held.occurrence_id.clone()))
                })
                .collect()
        };

        let Some(processor) = self.processor() else { return };

        for (id, occurrence_id) in stopped {
            tracing::warn!(
                message = id,
                occurrence = %occurrence_id,
                "lost the lease of job message {id} (occurrence {occurrence_id}) to another instance; cancelling its run"
            );
            processor.cancels.lose_lease(&occurrence_id);
        }
    }

    /// Asks the API for cancellations of the jobs running here, with long polls.
    async fn cancellation_loop(self: Arc<Self>, stop: CancellationToken) {
        while !stop.is_cancelled() {
            let Some(processor) = self.processor() else { return };

            let mut running = processor.cancels.running_ids();
            running.truncate(MAX_CANCELLATION_IDS);

            let started = Instant::now();

            let cancelled = tokio::select! {
                _ = stop.cancelled() => return,
                cancelled = self.client.cancellations(&running, CANCELLATION_WAIT_SECONDS) => cancelled,
            };

            match cancelled {
                Ok(ids) => {
                    let mut stopped = 0;

                    for id in ids {
                        if processor.cancels.cancel(&id, None) {
                            tracing::info!(occurrence = %id, "cancelling occurrence");
                            stopped += 1;
                        }
                    }

                    if stopped == 0
                        && started.elapsed() < MINIMUM_POLL_TIME
                        && sleep_or_stop(MINIMUM_POLL_TIME, &stop).await
                    {
                        return;
                    }
                }
                Err(error) => {
                    tracing::warn!(%error, delay = ?ERROR_DELAY, "could not ask for cancellations; trying again");

                    if sleep_or_stop(ERROR_DELAY, &stop).await {
                        return;
                    }
                }
            }
        }
    }

    /// Registers again after the API refused a heartbeat, for example because its database was restored.
    fn register_again(&self) {
        let (Some(this), Some(registration)) = (self.me.upgrade(), self.registration.get().cloned()) else { return };

        if self.registering.swap(true, Ordering::SeqCst) {
            return;
        }

        tokio::spawn(async move {
            match this.client.publish(QUEUE_WORKER_REGISTRATION, registration).await {
                Ok(()) => tracing::info!("registered again with the worker gateway"),
                Err(error) => tracing::warn!(%error, "could not register again with the worker gateway"),
            }

            this.registering.store(false, Ordering::SeqCst);
        });
    }

    async fn settle(&self, id: i64, lease_id: &str, settled: &AtomicBool, mut request: SettleRequest) {
        // Settled once: a retry or a dead letter is followed by the processor's ack.
        if settled.swap(true, Ordering::SeqCst) {
            return;
        }

        request.id = id;
        request.lease_id = lease_id.to_string();
        let settlement = request.settlement;

        // Not cancelled by shutdown: the outcome has to reach the API.
        match self.client.settle(request).await {
            Ok(true) => {}
            Ok(false) => {
                tracing::warn!(
                    message = id,
                    ?settlement,
                    "the job was settled after its lease was lost; the API delivers it again"
                );
            }
            Err(error) => {
                tracing::error!(message = id, ?settlement, %error, "could not settle the job; the API delivers it again when its lease expires");
            }
        }
    }
}

/// `jobNameInWorker` of a job message, read case-insensitively.
fn job_type_of(body: &[u8]) -> Option<String> {
    let serde_json::Value::Object(map) = serde_json::from_slice(body).ok()? else { return None };

    map.iter()
        .find(|(key, _)| key.eq_ignore_ascii_case("jobNameInWorker"))
        .and_then(|(_, value)| value.as_str().map(str::to_string))
}

impl Publisher for HttpTransport {
    /// Sends the processor's RabbitMQ-named messages to the gateway's endpoints.
    fn publish<'a>(
        &'a self,
        exchange: &'a str,
        routing_key: &'a str,
        body: Vec<u8>,
        _options: PublishOptions,
    ) -> BoxFuture<'a, Result<(), String>> {
        Box::pin(async move {
            if !exchange.is_empty() {
                return Err(format!("exchange {exchange:?} is not available over HTTP"));
            }

            let result = self.client.publish(routing_key, body).await;

            if routing_key == QUEUE_WORKER_HEARTBEAT {
                if let Err(error) = &result {
                    if error.is(StatusCode::FORBIDDEN) {
                        tracing::warn!(%error, "heartbeat refused; registering again");
                        self.register_again();
                    }
                }
            }

            result.map_err(|e| e.to_string())
        })
    }
}

/// Settles one leased job. Every outcome is reported once; failures are logged, because the
/// API delivers a job that is not settled again when its lease expires.
struct HttpSettler {
    transport: Arc<HttpTransport>,
    id: i64,
    /// Shared with the held lease: a redelivery while the job runs replaces it.
    lease_id: Arc<Mutex<String>>,
    retry_count: u32,
    settled: Arc<AtomicBool>,
}

impl HttpSettler {
    fn settle(&self, request: SettleRequest) -> BoxFuture<'_, Result<(), String>> {
        Box::pin(async move {
            let lease_id = self.lease_id.lock().unwrap().clone();
            self.transport.settle(self.id, &lease_id, &self.settled, request).await;
            Ok(())
        })
    }
}

impl Settler for HttpSettler {
    fn ack(&self) -> BoxFuture<'_, Result<(), String>> {
        self.settle(SettleRequest::new(Settlement::Ack))
    }

    fn nack(&self, requeue: bool) -> BoxFuture<'_, Result<(), String>> {
        if requeue {
            self.settle(SettleRequest::new(Settlement::Requeue))
        } else {
            self.reject("The worker rejected the message.".to_string())
        }
    }

    fn reject(&self, reason: String) -> BoxFuture<'_, Result<(), String>> {
        let mut request = SettleRequest::new(Settlement::DeadLetter);
        request.retry_count = self.retry_count;
        request.exception = Some(reason);
        self.settle(request)
    }

    fn schedule_retry(&self, retry: RetryRequest) -> Option<BoxFuture<'_, Result<(), String>>> {
        let wait_ms = (retry.not_before_ms - chrono::Utc::now().timestamp_millis()).max(0) as u64;

        let mut request = SettleRequest::new(Settlement::Retry);
        request.retry_count = retry.retry_count;
        request.max_retries = retry.max_retries;
        request.delay_seconds = wait_ms.div_ceil(1000);

        Some(self.settle(request))
    }

    fn dead_letter(&self, letter: DeadLetter) -> Option<BoxFuture<'_, Result<(), String>>> {
        let mut request = SettleRequest::new(Settlement::DeadLetter);
        request.retry_count = letter.retry_count;
        request.max_retries = letter.max_retries;
        request.exception = Some(letter.exception);
        request.status = Status::Failed;

        Some(self.settle(request))
    }
}
