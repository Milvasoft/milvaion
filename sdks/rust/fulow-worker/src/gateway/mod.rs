//! The API's worker gateway (`docs/portaldocs/37-worker-gateway.md` in the repository): with an
//! API on PostgreSQL only, workers lease their jobs and send their status updates, logs and
//! heartbeats over HTTP with an API key, instead of through a broker and Redis.

mod transport;

pub(crate) use transport::HttpTransport;

use crate::options::ResolvedHttp;
use crate::protocol::*;
use reqwest::header::{HeaderMap, HeaderValue, CONTENT_TYPE};
use reqwest::{Method, StatusCode};
use serde::{Deserialize, Serialize};
use std::sync::Arc;
use std::time::Duration;

/// Requests that fail on the way or with a 5xx or 429 are tried this often.
const ATTEMPTS: u32 = 3;

/// What happens to a leased job (`GatewaySettlement`).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u8)]
pub(crate) enum Settlement {
    Ack = 0,
    Requeue = 1,
    Retry = 2,
    DeadLetter = 3,
}

impl Serialize for Settlement {
    fn serialize<S: serde::Serializer>(&self, serializer: S) -> Result<S::Ok, S::Error> {
        serializer.serialize_u8(*self as u8)
    }
}

/// Identifies a leased job.
#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub(crate) struct Lease {
    pub id: i64,
    pub lease_id: String,
}

/// A leased job. `body` is the job message a broker would carry.
#[derive(Debug, Clone, Default, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub(crate) struct LeasedJob {
    pub id: i64,
    pub lease_id: String,
    pub occurrence_id: String,
    pub retry_count: i64,
    pub redelivered: bool,
    pub body: Option<String>,
}

#[derive(Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub(crate) struct LeaseResponse {
    pub lease_seconds: i64,
    pub jobs: Vec<LeasedJob>,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct LeaseRequest<'a> {
    worker_id: &'a str,
    /// The holder of the leases: the API refuses settlements and status updates of a job from an
    /// instance that no longer holds its lease.
    instance_id: &'a str,
    max_jobs: usize,
    wait_seconds: u64,
    excluded_job_types: Vec<String>,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct RenewRequest<'a> {
    worker_id: &'a str,
    leases: &'a [Lease],
}

#[derive(Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub(crate) struct RenewResponse {
    /// Leases still held and renewed.
    pub renewed: usize,
    /// Message ids of the request whose lease is no longer held, for example because another
    /// instance took the job over. Missing in API versions without lease fencing.
    pub lost: Vec<i64>,
}

/// Settles a leased job.
#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub(crate) struct SettleRequest {
    pub worker_id: String,
    pub id: i64,
    pub lease_id: String,
    pub settlement: Settlement,
    /// Retry: retries made including the next one. Dead letter: retries made.
    pub retry_count: u32,
    /// Retries allowed; 0 on a permanent failure.
    pub max_retries: u32,
    /// Retry: seconds before the next attempt.
    pub delay_seconds: u64,
    /// Dead letter: the failure.
    pub exception: Option<String>,
    /// Dead letter: the final status.
    pub status: Status,
}

impl SettleRequest {
    pub fn new(settlement: Settlement) -> Self {
        Self {
            worker_id: String::new(),
            id: 0,
            lease_id: String::new(),
            settlement,
            retry_count: 0,
            max_retries: 0,
            delay_seconds: 0,
            exception: None,
            status: Status::Failed,
        }
    }
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct CancellationRequest<'a> {
    worker_id: &'a str,
    occurrence_ids: &'a [String],
    wait_seconds: u64,
}

#[derive(Default, Deserialize)]
#[serde(rename_all = "camelCase", default)]
struct CancellationResponse {
    occurrence_ids: Vec<String>,
}

/// A request the gateway refused (`status` set) or that did not get an answer.
#[derive(Debug, Clone)]
pub(crate) struct GatewayError {
    pub status: Option<u16>,
    pub message: String,
}

impl GatewayError {
    /// Worth trying again: no answer, a server error or too many requests.
    fn is_transient(&self) -> bool {
        match self.status {
            None => true,
            Some(status) => status >= 500 || status == 429,
        }
    }

    pub fn is(&self, status: StatusCode) -> bool {
        self.status == Some(status.as_u16())
    }
}

impl std::fmt::Display for GatewayError {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.write_str(&self.message)
    }
}

/// Talks to `{base_url}/api/v1/worker-gateway/`.
pub(crate) struct GatewayClient {
    http: reqwest::Client,
    base: String,
    worker_id: String,
    instance_id: String,
    request_timeout: Duration,
    lease_wait_seconds: u64,
}

impl GatewayClient {
    pub fn new(cfg: &ResolvedHttp, worker_id: &str, instance_id: &str) -> Result<Self, String> {
        let mut headers = HeaderMap::new();
        let mut key = HeaderValue::from_str(&cfg.api_key).map_err(|_| "http.api_key contains invalid characters")?;
        // Keeps the key out of reqwest's debug output.
        key.set_sensitive(true);
        headers.insert("X-ApiKey", key);

        let http = reqwest::Client::builder()
            .tls_backend_preconfigured(tls_config(cfg.gateway_url.starts_with("https"))?)
            // A redirect would send the API key to another address.
            .redirect(reqwest::redirect::Policy::none())
            .default_headers(headers)
            .connect_timeout(cfg.request_timeout)
            .build()
            .map_err(|e| format!("creating the HTTP client: {e}"))?;

        Ok(Self {
            http,
            base: cfg.gateway_url.clone(),
            worker_id: worker_id.to_string(),
            instance_id: instance_id.to_string(),
            request_timeout: cfg.request_timeout,
            lease_wait_seconds: cfg.lease_wait_seconds,
        })
    }

    /// The gateway's address, for messages.
    pub fn base(&self) -> &str {
        &self.base
    }

    /// Checks that the gateway answers and accepts the key.
    pub async fn ping(&self) -> Result<(), GatewayError> {
        self.send(Method::GET, "ping", None, Duration::ZERO).await.map(|_| ())
    }

    /// Sends a worker message that a broker would carry to `queue`.
    pub async fn publish(&self, queue: &str, body: Vec<u8>) -> Result<(), GatewayError> {
        let path = match queue {
            QUEUE_WORKER_REGISTRATION => "register".to_string(),
            QUEUE_WORKER_HEARTBEAT => "heartbeat".to_string(),
            QUEUE_STATUS_UPDATES => "status".to_string(),
            QUEUE_WORKER_LOGS => format!("logs?workerId={}", encode_query(&self.worker_id)),
            _ => return Err(GatewayError { status: None, message: format!("{queue} is not available over HTTP") }),
        };

        // A late heartbeat is worthless; the next one replaces it.
        let attempts = if queue == QUEUE_WORKER_HEARTBEAT { 1 } else { ATTEMPTS };

        self.post_with_retry(&path, body, attempts).await
    }

    /// Asks for up to `max_jobs` jobs, waiting for one up to the lease wait.
    pub async fn lease(&self, max_jobs: usize, excluded_job_types: Vec<String>) -> Result<LeaseResponse, GatewayError> {
        let request = LeaseRequest {
            worker_id: &self.worker_id,
            instance_id: &self.instance_id,
            max_jobs,
            wait_seconds: self.lease_wait_seconds,
            excluded_job_types,
        };

        self.post("lease", &request, Duration::from_secs(self.lease_wait_seconds)).await
    }

    /// Renews leases; the answer says how many were still held and which were lost.
    pub async fn renew(&self, leases: &[Lease]) -> Result<RenewResponse, GatewayError> {
        let request = RenewRequest { worker_id: &self.worker_id, leases };

        self.post::<RenewResponse>("renew", &request, Duration::ZERO).await
    }

    /// Settles a job. Returns false when the lease was not held any more (409).
    pub async fn settle(&self, mut request: SettleRequest) -> Result<bool, GatewayError> {
        request.worker_id = self.worker_id.clone();
        let body = serde_json::to_vec(&request).expect("a settlement always serializes");

        match self.post_with_retry("settle", body, ATTEMPTS).await {
            Ok(()) => Ok(true),
            Err(error) if error.is(StatusCode::CONFLICT) => Ok(false),
            Err(error) => Err(error),
        }
    }

    /// Waits up to `wait_seconds` for cancellations of `occurrence_ids`.
    pub async fn cancellations(
        &self,
        occurrence_ids: &[String],
        wait_seconds: u64,
    ) -> Result<Vec<String>, GatewayError> {
        let request = CancellationRequest { worker_id: &self.worker_id, occurrence_ids, wait_seconds };

        Ok(self
            .post::<CancellationResponse>("cancellations", &request, Duration::from_secs(wait_seconds))
            .await?
            .occurrence_ids)
    }

    async fn post<T: serde::de::DeserializeOwned + Default>(
        &self,
        path: &str,
        body: &impl Serialize,
        wait: Duration,
    ) -> Result<T, GatewayError> {
        let body = serde_json::to_vec(body).expect("a gateway request always serializes");
        let answer = self.send(Method::POST, path, Some(body), wait).await?;

        if answer.is_empty() {
            return Ok(T::default());
        }

        serde_json::from_slice(&answer).map_err(|e| GatewayError {
            status: None,
            message: format!("the worker gateway answered {path} with invalid JSON: {e}"),
        })
    }

    async fn post_with_retry(&self, path: &str, body: Vec<u8>, attempts: u32) -> Result<(), GatewayError> {
        let mut attempt = 1;

        loop {
            match self.send(Method::POST, path, Some(body.clone()), Duration::ZERO).await {
                Ok(_) => return Ok(()),
                Err(error) if attempt < attempts && error.is_transient() => {
                    tracing::debug!(%error, path, attempt, attempts, "worker gateway request failed; trying again");
                    tokio::time::sleep(Duration::from_secs(attempt as u64)).await;
                    attempt += 1;
                }
                Err(error) => return Err(error),
            }
        }
    }

    async fn send(
        &self,
        method: Method,
        path: &str,
        body: Option<Vec<u8>>,
        wait: Duration,
    ) -> Result<Vec<u8>, GatewayError> {
        let route = path.split('?').next().unwrap_or(path);
        let mut request =
            self.http.request(method, format!("{}{path}", self.base)).timeout(wait + self.request_timeout);

        if let Some(body) = body {
            request = request.header(CONTENT_TYPE, "application/json; charset=utf-8").body(body);
        }

        let failed = |e: reqwest::Error| {
            let reason =
                if e.is_timeout() { "did not answer in time".to_string() } else { e.without_url().to_string() };
            GatewayError {
                status: None,
                message: format!("the worker gateway could not be reached for {route}: {reason}"),
            }
        };

        let response = request.send().await.map_err(failed)?;
        let status = response.status();
        let content = response.bytes().await.map_err(failed)?;

        if !status.is_success() {
            return Err(GatewayError {
                status: Some(status.as_u16()),
                message: format!(
                    "the worker gateway answered {} to {route}: {}",
                    status.as_u16(),
                    read_message(&content)
                ),
            });
        }

        Ok(content.to_vec())
    }
}

/// TLS with the ring provider, so no other crypto backend is compiled, and the system's CA
/// certificates. A plain http:// gateway needs no certificates.
fn tls_config(https: bool) -> Result<rustls::ClientConfig, String> {
    let mut roots = rustls::RootCertStore::empty();

    if https {
        let native = rustls_native_certs::load_native_certs();

        for error in &native.errors {
            tracing::debug!(%error, "could not load a system CA certificate");
        }

        let (added, _) = roots.add_parsable_certificates(native.certs);

        if added == 0 {
            return Err("no system CA certificates were found to verify the worker gateway".to_string());
        }
    }

    Ok(rustls::ClientConfig::builder_with_provider(Arc::new(rustls::crypto::ring::default_provider()))
        .with_safe_default_protocol_versions()
        .map_err(|e| format!("configuring TLS: {e}"))?
        .with_root_certificates(roots)
        .with_no_client_auth())
}

/// The `message` of an error answer.
fn read_message(content: &[u8]) -> String {
    serde_json::from_slice::<serde_json::Value>(content)
        .ok()
        .and_then(|v| v.get("message").and_then(|m| m.as_str()).map(str::to_string))
        .unwrap_or_default()
}

fn encode_query(value: &str) -> String {
    value
        .bytes()
        .map(|b| match b {
            b'A'..=b'Z' | b'a'..=b'z' | b'0'..=b'9' | b'-' | b'.' | b'_' | b'~' => (b as char).to_string(),
            _ => format!("%{b:02X}"),
        })
        .collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn settlement_serializes_like_the_api() {
        let mut request = SettleRequest::new(Settlement::Retry);
        request.id = 7;
        request.lease_id = "l".into();
        request.retry_count = 2;
        request.max_retries = 3;
        request.delay_seconds = 10;

        let json = serde_json::to_value(&request).unwrap();
        assert_eq!(
            json,
            serde_json::json!({
                "workerId": "", "id": 7, "leaseId": "l", "settlement": 2, "retryCount": 2,
                "maxRetries": 3, "delaySeconds": 10, "exception": null, "status": 3
            })
        );
    }

    #[test]
    fn renew_response_without_lost_leases_reads() {
        let old: RenewResponse = serde_json::from_str(r#"{"renewed":2}"#).unwrap();
        assert_eq!((old.renewed, old.lost), (2, vec![]));

        let fenced: RenewResponse = serde_json::from_str(r#"{"renewed":1,"lost":[7]}"#).unwrap();
        assert_eq!((fenced.renewed, fenced.lost), (1, vec![7]));
    }

    #[test]
    fn query_values_are_encoded() {
        assert_eq!(encode_query("a.b_c-d"), "a.b_c-d");
        assert_eq!(encode_query("a b&c"), "a%20b%26c");
    }

    #[test]
    fn error_message_is_read() {
        assert_eq!(read_message(br#"{"message":"nope"}"#), "nope");
        assert_eq!(read_message(b"<html>"), "");
    }
}
