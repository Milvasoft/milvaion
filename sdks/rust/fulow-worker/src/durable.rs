//! Durable execution: steps that run once per occurrence, long sleeps and event waits that
//! suspend the occurrence instead of holding the worker.
//!
//! See "Durable execution" in `docs/githubdocs/WORKER-PROTOCOL.md`.

use crate::broker::BoxFuture;
use crate::error::JobError;
use crate::protocol::time_string;
use chrono::{DateTime, Utc};
use serde::de::DeserializeOwned;
use serde::{Serialize, Serializer};
use serde_json::{Map, Value};
use std::collections::HashMap;
use std::future::Future;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use std::time::Duration;

/// The durable execution protocol version this SDK speaks. A resumed occurrence of a later
/// version fails permanently.
pub const DURABLE_PROTOCOL_VERSION: i64 = 1;

/// The longest result one step may record, as JSON.
pub(crate) const MAX_RESULT_LENGTH: usize = 256 * 1024;

/// The most durable calls one occurrence may make.
pub(crate) const MAX_CHECKPOINTS: u32 = 1000;

/// Sleeps up to this long wait in the worker; longer ones suspend the occurrence.
pub(crate) const INLINE_SLEEP_LIMIT: Duration = Duration::from_secs(10);

/// What `wait_for_event` returns: the event that arrived, or that none did before the timeout.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct DurableEvent {
    name: String,
    received: bool,
    payload: Option<String>,
}

impl DurableEvent {
    /// The event name waited for.
    pub fn name(&self) -> &str {
        &self.name
    }

    /// False when the wait timed out.
    pub fn received(&self) -> bool {
        self.received
    }

    /// The event's payload as JSON; `None` when it timed out or had none.
    pub fn payload(&self) -> Option<&str> {
        self.payload.as_deref()
    }

    /// The payload decoded as `T`; a missing payload decodes from `null`, so `Option<T>` accepts it.
    pub fn payload_as<T: DeserializeOwned>(&self) -> Result<T, JobError> {
        serde_json::from_str(self.payload.as_deref().filter(|p| !p.trim().is_empty()).unwrap_or("null")).map_err(|e| {
            JobError::new(format!(
                "the payload of event '{}' does not match {}: {e}",
                self.name,
                std::any::type_name::<T>()
            ))
        })
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum CheckpointKind {
    Step = 0,
    Sleep = 1,
    Event = 2,
}

impl Serialize for CheckpointKind {
    fn serialize<S: Serializer>(&self, serializer: S) -> Result<S::Ok, S::Error> {
        serializer.serialize_u8(*self as u8)
    }
}

fn serialize_time<S: Serializer>(time: &DateTime<Utc>, serializer: S) -> Result<S::Ok, S::Error> {
    serializer.serialize_str(&time_string(*time))
}

fn serialize_opt_time<S: Serializer>(time: &Option<DateTime<Utc>>, serializer: S) -> Result<S::Ok, S::Error> {
    match time {
        Some(time) => serializer.serialize_str(&time_string(*time)),
        None => serializer.serialize_none(),
    }
}

/// One durable call of an occurrence, by position.
#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub(crate) struct Checkpoint {
    pub seq: u32,
    pub kind: CheckpointKind,
    pub name: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub result: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none", serialize_with = "serialize_opt_time")]
    pub until: Option<DateTime<Utc>>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub correlation: Option<String>,
    pub done: bool,
    pub timed_out: bool,
    #[serde(serialize_with = "serialize_time")]
    pub created_at: DateTime<Utc>,
    #[serde(skip_serializing_if = "Option::is_none", serialize_with = "serialize_opt_time")]
    pub done_at: Option<DateTime<Utc>>,
}

/// The `durable` property of the body of a resumed occurrence.
#[derive(Debug, Clone, Default)]
pub(crate) struct DurableState {
    pub version: i64,
    pub resume: u32,
    pub checkpoints: Vec<Checkpoint>,
}

/// The `durable` property of a status update.
#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub(crate) struct DurableReport {
    pub version: i64,
    pub checkpoints: Vec<Checkpoint>,
    #[serde(skip_serializing_if = "Option::is_none", serialize_with = "serialize_opt_time")]
    pub suspend_until: Option<DateTime<Utc>>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub wait_seq: Option<u32>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub job: Option<Value>,
}

impl DurableReport {
    pub fn checkpoint(checkpoint: Checkpoint) -> Self {
        Self {
            version: DURABLE_PROTOCOL_VERSION,
            checkpoints: vec![checkpoint],
            suspend_until: None,
            wait_seq: None,
            job: None,
        }
    }
}

/// Finds a property by name, ignoring case, as everywhere in the job body.
fn property<'a>(object: &'a Map<String, Value>, name: &str) -> Option<&'a Value> {
    object.get(name).or_else(|| object.iter().find(|(k, _)| k.eq_ignore_ascii_case(name)).map(|(_, v)| v))
}

fn as_string(value: Option<&Value>) -> Option<String> {
    match value? {
        Value::String(s) => Some(s.clone()),
        Value::Null => None,
        other => Some(other.to_string()),
    }
}

fn as_int(value: Option<&Value>) -> Option<i64> {
    match value? {
        Value::Number(n) => n.as_i64(),
        Value::String(s) => s.trim().parse().ok(),
        _ => None,
    }
}

fn as_time(value: Option<&Value>) -> Result<Option<DateTime<Utc>>, String> {
    match value {
        None | Some(Value::Null) => Ok(None),
        Some(Value::String(s)) if s.is_empty() => Ok(None),
        Some(Value::String(s)) => parse_time(s).map(Some).ok_or_else(|| format!("cannot read {s:?} as a time")),
        Some(other) => Err(format!("cannot read {other} as a time")),
    }
}

/// Reads an ISO-8601 time; one without a zone is UTC.
pub(crate) fn parse_time(s: &str) -> Option<DateTime<Utc>> {
    if let Ok(t) = DateTime::parse_from_rfc3339(s) {
        return Some(t.with_timezone(&Utc));
    }

    ["%Y-%m-%dT%H:%M:%S%.f", "%Y-%m-%d %H:%M:%S%.f"]
        .iter()
        .find_map(|format| chrono::NaiveDateTime::parse_from_str(s, format).ok())
        .map(|t| t.and_utc())
}

fn parse_kind(value: Option<&Value>) -> Result<CheckpointKind, String> {
    match value {
        Some(Value::Number(n)) => match n.as_i64() {
            Some(0) => Ok(CheckpointKind::Step),
            Some(1) => Ok(CheckpointKind::Sleep),
            Some(2) => Ok(CheckpointKind::Event),
            _ => Err(format!("unknown durable checkpoint kind {n}")),
        },
        Some(Value::String(s)) => match s.to_ascii_lowercase().as_str() {
            "0" | "step" => Ok(CheckpointKind::Step),
            "1" | "sleep" => Ok(CheckpointKind::Sleep),
            "2" | "event" => Ok(CheckpointKind::Event),
            _ => Err(format!("unknown durable checkpoint kind {s:?}")),
        },
        _ => Err("a durable checkpoint has no kind".to_string()),
    }
}

fn parse_checkpoint(value: &Value) -> Result<Checkpoint, String> {
    let Value::Object(object) = value else { return Err("a durable checkpoint is not an object".to_string()) };
    let seq = as_int(property(object, "seq")).ok_or("a durable checkpoint has no seq")?;

    Ok(Checkpoint {
        seq: u32::try_from(seq).map_err(|_| format!("invalid durable checkpoint seq {seq}"))?,
        kind: parse_kind(property(object, "kind"))?,
        name: as_string(property(object, "name")).unwrap_or_default(),
        result: as_string(property(object, "result")),
        until: as_time(property(object, "until"))?,
        correlation: as_string(property(object, "correlation")),
        done: property(object, "done").and_then(Value::as_bool).unwrap_or(false),
        timed_out: property(object, "timedOut").and_then(Value::as_bool).unwrap_or(false),
        created_at: as_time(property(object, "createdAt"))?.unwrap_or_default(),
        done_at: as_time(property(object, "doneAt"))?,
    })
}

/// Reads the optional `durable` property of a job body, matching every name case-insensitively.
/// `Ok(None)` when there is none.
pub(crate) fn parse_durable_state(body: &[u8]) -> Result<Option<DurableState>, String> {
    let Ok(Value::Object(job)) = serde_json::from_slice::<Value>(body) else { return Ok(None) };

    let durable = match property(&job, "durable") {
        None | Some(Value::Null) => return Ok(None),
        Some(Value::Object(durable)) => durable,
        Some(_) => return Err("the durable state of the job is not an object".to_string()),
    };

    let checkpoints = match property(durable, "checkpoints") {
        None | Some(Value::Null) => Vec::new(),
        Some(Value::Array(list)) => list.iter().map(parse_checkpoint).collect::<Result<_, _>>()?,
        Some(_) => return Err("the durable checkpoints of the job are not a list".to_string()),
    };

    Ok(Some(DurableState {
        version: as_int(property(durable, "version")).unwrap_or(DURABLE_PROTOCOL_VERSION),
        resume: as_int(property(durable, "resume")).and_then(|r| u32::try_from(r).ok()).unwrap_or(0),
        checkpoints,
    }))
}

/// The job body as received, without its `durable` property: the API puts the current one in
/// when it resumes the occurrence.
pub(crate) fn durable_job_body(body: &[u8]) -> Option<Value> {
    let Ok(Value::Object(mut job)) = serde_json::from_slice::<Value>(body) else { return None };

    job.retain(|key, _| !key.eq_ignore_ascii_case("durable"));

    Some(Value::Object(job))
}

/// Reports a finished checkpoint right away.
pub(crate) type PublishCheckpoint = Arc<dyn Fn(Checkpoint) -> BoxFuture<'static, ()> + Send + Sync>;

#[derive(Default)]
struct RuntimeState {
    history: HashMap<u32, Checkpoint>,
    recorded: Vec<Checkpoint>,
    next: u32,
    suspension: Option<(DateTime<Utc>, Option<u32>)>,
}

/// The durable calls of one run of an occurrence: replays what earlier runs recorded, records
/// what this run does, and suspends the occurrence when it has to wait.
pub(crate) struct DurableRuntime {
    state: Mutex<RuntimeState>,
    busy: AtomicBool,
    resume: u32,
    version: i64,
    publish: Option<PublishCheckpoint>,
}

/// Lets the next durable call in when the current one ends, also when its future is dropped.
struct Busy<'a>(&'a AtomicBool);

impl Drop for Busy<'_> {
    fn drop(&mut self) {
        self.0.store(false, Ordering::SeqCst);
    }
}

impl DurableRuntime {
    pub fn new(state: Option<DurableState>, publish: Option<PublishCheckpoint>) -> Self {
        let state = state.unwrap_or(DurableState { version: DURABLE_PROTOCOL_VERSION, ..Default::default() });
        let history = state.checkpoints.into_iter().map(|cp| (cp.seq, cp)).collect();

        Self {
            state: Mutex::new(RuntimeState { history, ..Default::default() }),
            busy: AtomicBool::new(false),
            resume: state.resume,
            version: state.version,
            publish,
        }
    }

    /// How often the occurrence was resumed before this run: 0 for the first run.
    pub fn resume(&self) -> u32 {
        self.resume
    }

    /// The permanent failure of an occurrence suspended with a newer protocol.
    pub fn version_error(&self) -> Option<JobError> {
        (self.version > DURABLE_PROTOCOL_VERSION).then(|| {
            JobError::permanent(format!(
                "The occurrence was suspended with durable protocol version {}, and this worker speaks version {DURABLE_PROTOCOL_VERSION}. Upgrade the worker SDK.",
                self.version
            ))
        })
    }

    pub fn is_suspended(&self) -> bool {
        self.state.lock().unwrap().suspension.is_some()
    }

    /// The report of a suspended run, and the event name it waits for; `None` if it did not suspend.
    pub fn report(&self) -> Option<(DurableReport, Option<String>)> {
        let state = self.state.lock().unwrap();
        let (until, wait_seq) = state.suspension?;
        let waits_for = wait_seq.and_then(|seq| state.history.get(&seq)).map(|cp| cp.name.clone());

        Some((
            DurableReport {
                version: DURABLE_PROTOCOL_VERSION,
                checkpoints: state.recorded.clone(),
                suspend_until: Some(until),
                wait_seq,
                job: None,
            },
            waits_for,
        ))
    }

    /// One durable call at a time, and none after the run suspended: code that ignored the
    /// suspension is told again.
    fn enter(&self) -> Result<Busy<'_>, JobError> {
        if let Some((until, _)) = self.state.lock().unwrap().suspension {
            return Err(JobError::suspended(
                until,
                "The occurrence is suspended; durable calls are not possible until it is resumed.",
            ));
        }

        if self.busy.swap(true, Ordering::SeqCst) {
            return Err(JobError::new(
                "Durable calls must not run in parallel: await each one before the next, so every replay makes them in the same order.",
            ));
        }

        Ok(Busy(&self.busy))
    }

    /// The position of the next call and what an earlier run recorded there.
    fn current(&self) -> (u32, Option<Checkpoint>) {
        let state = self.state.lock().unwrap();

        (state.next, state.history.get(&state.next).cloned())
    }

    fn advance(&self) {
        self.state.lock().unwrap().next += 1;
    }

    async fn record(&self, checkpoint: Checkpoint, publish: bool) {
        {
            let mut state = self.state.lock().unwrap();
            state.history.insert(checkpoint.seq, checkpoint.clone());
            state.recorded.push(checkpoint.clone());
        }

        if let (true, Some(publish)) = (publish, &self.publish) {
            publish(checkpoint).await;
        }
    }

    fn suspend(&self, until: DateTime<Utc>, wait_seq: Option<u32>, reason: String) -> JobError {
        self.state.lock().unwrap().suspension = Some((until, wait_seq));

        JobError::suspended(until, reason)
    }

    pub async fn step<T, F, Fut>(&self, name: &str, f: F) -> Result<T, JobError>
    where
        T: Serialize + DeserializeOwned,
        F: FnOnce() -> Fut,
        Fut: Future<Output = Result<T, JobError>>,
    {
        validate_name(name, "step")?;

        let _busy = self.enter()?;
        let (seq, recorded) = self.current();

        if let Some(recorded) = &recorded {
            check_match(recorded, CheckpointKind::Step, name, seq)?;

            if recorded.done {
                self.advance();

                let text = recorded.result.as_deref().filter(|r| !r.trim().is_empty()).unwrap_or("null");

                return serde_json::from_str(text).map_err(|e| {
                    JobError::permanent(format!(
                        "The recorded result of step '{name}' (position {seq}) cannot be read as {}: {e}",
                        std::any::type_name::<T>()
                    ))
                });
            }
        }

        check_room(seq)?;

        let started = Utc::now();
        let value = f().await?;
        let json = serde_json::to_string(&value).map_err(|e| {
            JobError::permanent(format!("The result of step '{name}' cannot be serialized to JSON: {e}"))
        })?;
        let length = json.encode_utf16().count();

        if length > MAX_RESULT_LENGTH {
            return Err(JobError::permanent(format!(
                "The result of step '{name}' is {length} characters as JSON; a step may record at most {MAX_RESULT_LENGTH}. Store large data elsewhere (files, the key/value store) and return a reference."
            )));
        }

        self.advance();
        self.record(
            Checkpoint {
                seq,
                kind: CheckpointKind::Step,
                name: name.to_string(),
                result: Some(json),
                until: None,
                correlation: None,
                done: true,
                timed_out: false,
                created_at: started,
                done_at: Some(Utc::now()),
            },
            true,
        )
        .await;

        Ok(value)
    }

    pub async fn sleep(&self, duration: Duration) -> Result<(), JobError> {
        let _busy = self.enter()?;
        let (seq, recorded) = self.current();
        let now = Utc::now();

        if let Some(recorded) = recorded {
            check_match(&recorded, CheckpointKind::Sleep, "sleep", seq)?;

            match recorded.until {
                // Sent again before the timer was due, for example after a crash: wait for the rest of it.
                Some(until) if !recorded.done && until > now => {
                    return Err(self.suspend(until, None, format!("Sleeping until {}.", time_string(until))));
                }
                _ => {
                    self.advance();

                    if !recorded.done {
                        self.record(finished(recorded, now), true).await;
                    }

                    return Ok(());
                }
            }
        }

        check_room(seq)?;

        let until = later(now, duration);
        let mut checkpoint = Checkpoint {
            seq,
            kind: CheckpointKind::Sleep,
            name: "sleep".to_string(),
            result: None,
            until: Some(until),
            correlation: None,
            done: false,
            timed_out: false,
            created_at: now,
            done_at: None,
        };

        if duration <= INLINE_SLEEP_LIMIT {
            tokio::time::sleep(duration).await;

            self.advance();
            checkpoint.done = true;
            checkpoint.done_at = Some(Utc::now());
            self.record(checkpoint, true).await;

            return Ok(());
        }

        self.record(checkpoint, false).await;

        Err(self.suspend(until, None, format!("Sleeping until {}.", time_string(until))))
    }

    pub async fn wait_for_event(
        &self,
        name: &str,
        timeout: Duration,
        correlation: Option<&str>,
    ) -> Result<DurableEvent, JobError> {
        validate_name(name, "event")?;

        if timeout.is_zero() {
            return Err(JobError::new("The timeout of a durable event wait must be positive."));
        }

        if correlation.is_some_and(|c| c.chars().count() > 200) {
            return Err(JobError::new("A correlation is at most 200 characters."));
        }

        let _busy = self.enter()?;
        let (seq, recorded) = self.current();
        let now = Utc::now();

        if let Some(recorded) = recorded {
            check_match(&recorded, CheckpointKind::Event, name, seq)?;

            if recorded.done {
                self.advance();

                return Ok(DurableEvent {
                    name: name.to_string(),
                    received: !recorded.timed_out,
                    payload: if recorded.timed_out { None } else { recorded.result },
                });
            }

            match recorded.until {
                Some(until) if until > now => {
                    return Err(self.suspend(
                        until,
                        Some(seq),
                        format!("Waiting for event '{name}' until {}.", time_string(until)),
                    ));
                }
                _ => {
                    self.advance();

                    let mut timed_out = finished(recorded, now);
                    timed_out.timed_out = true;
                    self.record(timed_out, true).await;

                    return Ok(DurableEvent { name: name.to_string(), received: false, payload: None });
                }
            }
        }

        check_room(seq)?;

        let until = later(now, timeout);

        self.record(
            Checkpoint {
                seq,
                kind: CheckpointKind::Event,
                name: name.to_string(),
                result: None,
                until: Some(until),
                correlation: correlation.filter(|c| !c.is_empty()).map(str::to_string),
                done: false,
                timed_out: false,
                created_at: now,
                done_at: None,
            },
            false,
        )
        .await;

        Err(self.suspend(until, Some(seq), format!("Waiting for event '{name}' until {}.", time_string(until))))
    }
}

/// `now + duration`, capped at the latest time there is.
fn later(now: DateTime<Utc>, duration: Duration) -> DateTime<Utc> {
    chrono::Duration::from_std(duration)
        .ok()
        .and_then(|d| now.checked_add_signed(d))
        .unwrap_or(DateTime::<Utc>::MAX_UTC)
}

fn finished(mut checkpoint: Checkpoint, now: DateTime<Utc>) -> Checkpoint {
    checkpoint.done = true;
    checkpoint.done_at = Some(now);
    checkpoint
}

fn check_room(seq: u32) -> Result<(), JobError> {
    if seq >= MAX_CHECKPOINTS {
        return Err(JobError::permanent(format!(
            "An occurrence may make at most {MAX_CHECKPOINTS} durable calls. Split the work into several jobs or workflow steps."
        )));
    }

    Ok(())
}

fn validate_name(name: &str, what: &str) -> Result<(), JobError> {
    if name.trim().is_empty() {
        return Err(JobError::new(format!("A durable {what} needs a name.")));
    }

    if name.chars().count() > 100 {
        return Err(JobError::new(format!("A durable {what} name is at most 100 characters.")));
    }

    Ok(())
}

fn check_match(recorded: &Checkpoint, kind: CheckpointKind, name: &str, seq: u32) -> Result<(), JobError> {
    if recorded.kind == kind && recorded.name == name {
        return Ok(());
    }

    Err(JobError::permanent(format!(
        "Durable replay does not match at position {seq}: the code called {}, but the occurrence recorded {} there. \
         The code between durable calls must take the same path on every replay: read the clock, random numbers and outside data inside a step, \
         and do not reorder, rename or remove steps of occurrences that are still suspended.",
        describe(kind, name),
        describe(recorded.kind, &recorded.name)
    )))
}

fn describe(kind: CheckpointKind, name: &str) -> String {
    match kind {
        CheckpointKind::Step => format!("step '{name}'"),
        CheckpointKind::Sleep => "a sleep".to_string(),
        CheckpointKind::Event => format!("a wait for event '{name}'"),
    }
}
