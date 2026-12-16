package milvaion

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"strings"
	"sync"
	"sync/atomic"
	"time"
	"unicode/utf16"
)

// Durable execution lets a job sleep for hours or wait for an event without holding a worker.
// See "Durable execution" in docs/githubdocs/WORKER-PROTOCOL.md.

// DurableProtocolVersion is the durable execution protocol version this SDK speaks. A resumed
// occurrence of a later version fails permanently.
const DurableProtocolVersion = 1

const (
	// durableMaxResultLength is the longest result one step may record, as JSON.
	durableMaxResultLength = 256 * 1024
	// durableMaxCheckpoints is the most durable calls one occurrence may make.
	durableMaxCheckpoints = 1000
	// durableInlineSleepLimit: sleeps up to this long wait in the worker; longer ones suspend.
	durableInlineSleepLimit = 10 * time.Second
)

// ErrSuspended is what durable calls return once the occurrence has to wait for a timer or an
// event: return it from the handler (errors.Is(err, ErrSuspended) is true for the error a call
// returns). The worker reports the occurrence Suspended, frees its slot, and the API sends the
// job again when the wait is over. The job code then runs from the start and every finished
// durable call returns its recorded result.
//
// A handler that ignores the error is still suspended: every later durable call of the run
// returns it again, and the handler's result is ignored.
var ErrSuspended = errors.New("milvaion: the occurrence is suspended")

// SuspendedError is the error a durable call returns when the occurrence suspends.
type SuspendedError struct {
	// Until is when the occurrence is sent again at the latest (UTC).
	Until time.Time
	// Reason says what the occurrence waits for.
	Reason string
}

func (e *SuspendedError) Error() string { return e.Reason }

// Is makes errors.Is(err, ErrSuspended) true.
func (e *SuspendedError) Is(target error) bool { return target == ErrSuspended }

// DurableEvent is what WaitForEvent returns: the event that arrived, or that none did before the timeout.
type DurableEvent struct {
	// Name is the event name waited for.
	Name string
	// Received is false when the wait timed out.
	Received bool
	// Payload is the event's payload as JSON; nil when it timed out or had none.
	Payload json.RawMessage
}

// Bind decodes the payload into v. A missing payload leaves v unchanged.
func (e *DurableEvent) Bind(v any) error {
	if e == nil || len(bytes.TrimSpace(e.Payload)) == 0 {
		return nil
	}

	return json.Unmarshal(e.Payload, v)
}

type durableKind int

const (
	durableStep durableKind = iota
	durableSleep
	durableEvent
)

// UnmarshalJSON accepts the number and, to be lenient, the name.
func (k *durableKind) UnmarshalJSON(b []byte) error {
	var n int

	if err := json.Unmarshal(b, &n); err == nil {
		*k = durableKind(n)
		return nil
	}

	var s string

	if err := json.Unmarshal(b, &s); err != nil {
		return err
	}

	switch strings.ToLower(s) {
	case "step":
		*k = durableStep
	case "sleep":
		*k = durableSleep
	case "event":
		*k = durableEvent
	default:
		return fmt.Errorf("unknown durable checkpoint kind %q", s)
	}

	return nil
}

// durableTime is a UTC time that also reads times without a zone (as UTC).
type durableTime struct{ time.Time }

func (t durableTime) MarshalJSON() ([]byte, error) {
	return json.Marshal(t.UTC().Format(time.RFC3339Nano))
}

func (t *durableTime) UnmarshalJSON(b []byte) error {
	var s string

	if err := json.Unmarshal(b, &s); err != nil {
		return err
	}

	if s == "" {
		t.Time = time.Time{}
		return nil
	}

	for _, layout := range []string{time.RFC3339Nano, "2006-01-02T15:04:05.999999999", "2006-01-02 15:04:05.999999999"} {
		if parsed, err := time.Parse(layout, s); err == nil {
			t.Time = parsed.UTC()
			return nil
		}
	}

	return fmt.Errorf("cannot read %q as a time", s)
}

func newDurableTime(t time.Time) *durableTime { return &durableTime{t.UTC()} }

// durableCheckpoint is one durable call of an occurrence, by position.
type durableCheckpoint struct {
	Seq         int          `json:"seq"`
	Kind        durableKind  `json:"kind"`
	Name        string       `json:"name"`
	Result      *string      `json:"result,omitempty"`
	Until       *durableTime `json:"until,omitempty"`
	Correlation *string      `json:"correlation,omitempty"`
	Done        bool         `json:"done"`
	TimedOut    bool         `json:"timedOut"`
	CreatedAt   durableTime  `json:"createdAt"`
	DoneAt      *durableTime `json:"doneAt,omitempty"`
}

// durableState is the `durable` property of the body of a resumed occurrence.
type durableState struct {
	Version     int                 `json:"version"`
	Resume      int                 `json:"resume"`
	Checkpoints []durableCheckpoint `json:"checkpoints"`
}

// durableReport is the `durable` property of a status update.
type durableReport struct {
	Version      int                 `json:"version"`
	Checkpoints  []durableCheckpoint `json:"checkpoints"`
	SuspendUntil *durableTime        `json:"suspendUntil,omitempty"`
	WaitSeq      *int                `json:"waitSeq,omitempty"`
	Job          json.RawMessage     `json:"job,omitempty"`
}

// parseDurableState reads the optional `durable` property of a job body, matching its name
// case-insensitively. It returns nil when there is none. encoding/json matches the nested field
// names case-insensitively itself.
func parseDurableState(body []byte) (*durableState, error) {
	var fields map[string]json.RawMessage

	if err := json.Unmarshal(body, &fields); err != nil {
		return nil, nil
	}

	for key, raw := range fields {
		if !strings.EqualFold(key, "durable") {
			continue
		}

		if trimmed := bytes.TrimSpace(raw); len(trimmed) == 0 || string(trimmed) == "null" {
			return nil, nil
		}

		state := &durableState{Version: DurableProtocolVersion}

		if err := json.Unmarshal(raw, state); err != nil {
			return nil, fmt.Errorf("the durable state of the job cannot be read: %w", err)
		}

		return state, nil
	}

	return nil, nil
}

// durableJobBody is the job body as received, without its `durable` property: the API puts the
// current one in when it resumes the occurrence.
func durableJobBody(body []byte) json.RawMessage {
	var fields map[string]json.RawMessage

	if err := json.Unmarshal(body, &fields); err != nil || fields == nil {
		return nil
	}

	for key := range fields {
		if strings.EqualFold(key, "durable") {
			delete(fields, key)
		}
	}

	out, err := json.Marshal(fields)

	if err != nil {
		return nil
	}

	return out
}

type durableSuspension struct {
	until   time.Time
	waitSeq *int
}

// durableRuntime holds the durable calls of one run of an occurrence: it replays what earlier runs
// recorded, records what this run does, and suspends the occurrence when it has to wait.
type durableRuntime struct {
	mu         sync.Mutex
	history    map[int]durableCheckpoint
	recorded   []durableCheckpoint
	next       int
	suspension *durableSuspension
	busy       atomic.Bool

	resume  int
	version int
	publish func(durableCheckpoint)
	sleep   func(ctx context.Context, d time.Duration) error
	clock   func() time.Time
}

func newDurableRuntime(state *durableState) *durableRuntime {
	r := &durableRuntime{history: map[int]durableCheckpoint{}, version: DurableProtocolVersion, sleep: sleepContext, clock: time.Now}

	if state != nil {
		r.resume = max(0, state.Resume)
		r.version = state.Version

		for _, cp := range state.Checkpoints {
			r.history[cp.Seq] = cp
		}
	}

	return r
}

// versionError is the permanent failure of an occurrence suspended by a newer protocol.
func (r *durableRuntime) versionError() error {
	if r.version <= DurableProtocolVersion {
		return nil
	}

	return Permanentf("The occurrence was suspended with durable protocol version %d, and this worker speaks version %d. Upgrade the worker SDK.", r.version, DurableProtocolVersion)
}

func (r *durableRuntime) suspended() *durableSuspension {
	r.mu.Lock()
	defer r.mu.Unlock()

	return r.suspension
}

// report is what a suspended run sends with its Suspended status; nil if it did not suspend.
func (r *durableRuntime) report() *durableReport {
	r.mu.Lock()
	defer r.mu.Unlock()

	if r.suspension == nil {
		return nil
	}

	return &durableReport{
		Version:      DurableProtocolVersion,
		Checkpoints:  append([]durableCheckpoint{}, r.recorded...),
		SuspendUntil: newDurableTime(r.suspension.until),
		WaitSeq:      r.suspension.waitSeq,
	}
}

// waitName is the event name of the wait the run suspended at, if any.
func (r *durableRuntime) waitName() string {
	r.mu.Lock()
	defer r.mu.Unlock()

	if r.suspension == nil || r.suspension.waitSeq == nil {
		return ""
	}

	return r.history[*r.suspension.waitSeq].Name
}

// enter lets one durable call in at a time, and none after the run suspended.
func (r *durableRuntime) enter() (func(), error) {
	if s := r.suspended(); s != nil {
		return nil, &SuspendedError{Until: s.until, Reason: "The occurrence is suspended; durable calls are not possible until it is resumed."}
	}

	if !r.busy.CompareAndSwap(false, true) {
		return nil, errors.New("Durable calls must not run in parallel: finish each one before the next, so every replay makes them in the same order.")
	}

	return func() { r.busy.Store(false) }, nil
}

func (r *durableRuntime) lookup(seq int) (durableCheckpoint, bool) {
	r.mu.Lock()
	defer r.mu.Unlock()

	cp, ok := r.history[seq]

	return cp, ok
}

func (r *durableRuntime) record(cp durableCheckpoint, publish bool) {
	r.mu.Lock()
	r.history[cp.Seq] = cp
	r.recorded = append(r.recorded, cp)
	r.mu.Unlock()

	if publish && r.publish != nil {
		r.publish(cp)
	}
}

func (r *durableRuntime) suspend(until time.Time, waitSeq *int, reason string) error {
	r.mu.Lock()
	r.suspension = &durableSuspension{until: until.UTC(), waitSeq: waitSeq}
	r.mu.Unlock()

	return &SuspendedError{Until: until.UTC(), Reason: reason}
}

// step runs fn once per occurrence and returns its result as JSON; ran says whether fn ran in this call.
func (r *durableRuntime) step(ctx context.Context, name string, fn func(context.Context) (any, error)) (result json.RawMessage, ran bool, err error) {
	if fn == nil {
		return nil, false, errors.New("a durable step needs a function")
	}

	if err := validateDurableName(name, "step"); err != nil {
		return nil, false, err
	}

	leave, err := r.enter()

	if err != nil {
		return nil, false, err
	}

	defer leave()

	seq := r.next
	recorded, found := r.lookup(seq)

	if found {
		if err := matchCheckpoint(recorded, durableStep, name, seq); err != nil {
			return nil, false, err
		}

		if recorded.Done {
			r.next++

			if recorded.Result == nil {
				return nil, false, nil
			}

			return json.RawMessage(*recorded.Result), false, nil
		}
	}

	if err := checkDurableRoom(seq); err != nil {
		return nil, false, err
	}

	startedAt := r.clock()
	value, err := fn(ctx)

	if err != nil {
		return nil, true, err
	}

	encoded, err := json.Marshal(value)

	if err != nil {
		return nil, true, Permanent(fmt.Errorf("the result of step '%s' cannot be serialized to JSON: %w", name, err))
	}

	if n := jsonTextLength(encoded); n > durableMaxResultLength {
		return nil, true, Permanentf("The result of step '%s' is %d characters as JSON; a step may record at most %d. Store large data elsewhere (files, the key/value store) and return a reference.", name, n, durableMaxResultLength)
	}

	text := string(encoded)
	r.next++
	r.record(durableCheckpoint{Seq: seq, Kind: durableStep, Name: name, Result: &text, Done: true, CreatedAt: durableTime{startedAt.UTC()}, DoneAt: newDurableTime(r.clock())}, true)

	return encoded, true, nil
}

func (r *durableRuntime) sleepFor(ctx context.Context, d time.Duration) error {
	if d < 0 {
		return errors.New("a durable sleep cannot be negative")
	}

	leave, err := r.enter()

	if err != nil {
		return err
	}

	defer leave()

	seq := r.next
	now := r.clock()

	if recorded, found := r.lookup(seq); found {
		if err := matchCheckpoint(recorded, durableSleep, "sleep", seq); err != nil {
			return err
		}

		if recorded.Done || recorded.Until == nil || !recorded.Until.After(now) {
			r.next++

			if !recorded.Done {
				r.record(finishedCheckpoint(recorded, now), true)
			}

			return nil
		}

		// Sent again before the timer was due, for example after a crash: wait for the rest of it.
		return r.suspend(recorded.Until.Time, nil, "Sleeping until "+recorded.Until.UTC().Format(time.RFC3339Nano)+".")
	}

	if err := checkDurableRoom(seq); err != nil {
		return err
	}

	until := now.Add(d)

	if d <= durableInlineSleepLimit {
		if err := r.sleep(ctx, d); err != nil {
			return err
		}

		r.next++
		r.record(durableCheckpoint{Seq: seq, Kind: durableSleep, Name: "sleep", Until: newDurableTime(until), Done: true, CreatedAt: durableTime{now.UTC()}, DoneAt: newDurableTime(r.clock())}, true)

		return nil
	}

	r.record(durableCheckpoint{Seq: seq, Kind: durableSleep, Name: "sleep", Until: newDurableTime(until), CreatedAt: durableTime{now.UTC()}}, false)

	return r.suspend(until, nil, "Sleeping until "+until.UTC().Format(time.RFC3339Nano)+".")
}

func (r *durableRuntime) waitForEvent(name string, timeout time.Duration, correlation string) (*DurableEvent, error) {
	if err := validateDurableName(name, "event"); err != nil {
		return nil, err
	}

	if timeout <= 0 {
		return nil, errors.New("the timeout of a durable event wait must be positive")
	}

	if len([]rune(correlation)) > 200 {
		return nil, errors.New("a correlation is at most 200 characters")
	}

	leave, err := r.enter()

	if err != nil {
		return nil, err
	}

	defer leave()

	seq := r.next
	now := r.clock()

	if recorded, found := r.lookup(seq); found {
		if err := matchCheckpoint(recorded, durableEvent, name, seq); err != nil {
			return nil, err
		}

		if recorded.Done {
			r.next++

			if recorded.TimedOut {
				return &DurableEvent{Name: name}, nil
			}

			event := &DurableEvent{Name: name, Received: true}

			if recorded.Result != nil {
				event.Payload = json.RawMessage(*recorded.Result)
			}

			return event, nil
		}

		if recorded.Until == nil || !recorded.Until.After(now) {
			r.next++

			timedOut := finishedCheckpoint(recorded, now)
			timedOut.TimedOut = true
			r.record(timedOut, true)

			return &DurableEvent{Name: name}, nil
		}

		waitSeq := seq

		return nil, r.suspend(recorded.Until.Time, &waitSeq, fmt.Sprintf("Waiting for event '%s' until %s.", name, recorded.Until.UTC().Format(time.RFC3339Nano)))
	}

	if err := checkDurableRoom(seq); err != nil {
		return nil, err
	}

	until := now.Add(timeout)
	cp := durableCheckpoint{Seq: seq, Kind: durableEvent, Name: name, Until: newDurableTime(until), CreatedAt: durableTime{now.UTC()}}

	if correlation != "" {
		c := correlation
		cp.Correlation = &c
	}

	r.record(cp, false)
	waitSeq := seq

	return nil, r.suspend(until, &waitSeq, fmt.Sprintf("Waiting for event '%s' until %s.", name, until.UTC().Format(time.RFC3339Nano)))
}

func finishedCheckpoint(cp durableCheckpoint, now time.Time) durableCheckpoint {
	cp.Done = true
	cp.DoneAt = newDurableTime(now)

	return cp
}

func checkDurableRoom(seq int) error {
	if seq >= durableMaxCheckpoints {
		return Permanentf("An occurrence may make at most %d durable calls. Split the work into several jobs or workflow steps.", durableMaxCheckpoints)
	}

	return nil
}

func validateDurableName(name, what string) error {
	if strings.TrimSpace(name) == "" {
		return fmt.Errorf("a durable %s needs a name", what)
	}

	if len([]rune(name)) > 100 {
		return fmt.Errorf("a durable %s name is at most 100 characters", what)
	}

	return nil
}

func matchCheckpoint(recorded durableCheckpoint, kind durableKind, name string, seq int) error {
	if recorded.Kind == kind && recorded.Name == name {
		return nil
	}

	return Permanentf("Durable replay does not match at position %d: the code called %s, but the occurrence recorded %s there. "+
		"The code between durable calls must take the same path on every replay: read the clock, random numbers and outside data inside a step, "+
		"and do not reorder, rename or remove steps of occurrences that are still suspended.",
		seq, describeDurableCall(kind, name), describeDurableCall(recorded.Kind, recorded.Name))
}

func describeDurableCall(kind durableKind, name string) string {
	switch kind {
	case durableStep:
		return "step '" + name + "'"
	case durableSleep:
		return "a sleep"
	default:
		return "a wait for event '" + name + "'"
	}
}

// jsonTextLength counts characters the way the API does (UTF-16 code units).
func jsonTextLength(b []byte) int {
	n := 0

	for _, r := range string(b) {
		n += utf16.RuneLen(r)
	}

	return n
}

// durable returns the job's durable runtime, creating one without history for a Job built
// outside a worker (for example in a unit test).
func (j *Job) durable() *durableRuntime {
	j.durableOnce.Do(func() {
		if j.runtime == nil {
			j.runtime = newDurableRuntime(nil)
		}
	})

	return j.runtime
}

// Resume is how often the occurrence was resumed before this run: 0 for the first run.
func (j *Job) Resume() int { return j.durable().resume }

// Step runs fn once per occurrence and records its result. When the occurrence is resumed, the
// job code runs again from the start, and Step returns the recorded result without running fn.
// The result is returned as JSON in both cases; use the generic Step function for a typed result.
//
// Durable calls (Step, Sleep, WaitForEvent) are matched by their order: the code between them
// must take the same path on every run, and they must not run in parallel. Read the clock,
// random numbers and outside data inside a step. A result is at most 262144 characters as JSON.
//
// An error from fn is returned as-is and nothing is recorded, so a retry runs fn again.
func (j *Job) Step(ctx context.Context, name string, fn func(ctx context.Context) (any, error)) (json.RawMessage, error) {
	result, _, err := j.durable().step(ctx, name, fn)

	return result, err
}

// Step is the typed form of Job.Step: it returns fn's result on the run that runs fn, and the
// recorded result decoded into T on later runs. A recorded result that cannot be decoded into T
// fails the occurrence permanently.
func Step[T any](ctx context.Context, job *Job, name string, fn func(ctx context.Context) (T, error)) (T, error) {
	var value T

	if fn == nil {
		return value, errors.New("a durable step needs a function")
	}

	raw, ran, err := job.durable().step(ctx, name, func(ctx context.Context) (any, error) {
		v, err := fn(ctx)
		value = v

		return v, err
	})

	if err != nil || ran {
		return value, err
	}

	var zero T

	if len(bytes.TrimSpace(raw)) == 0 {
		return zero, nil
	}

	if err := json.Unmarshal(raw, &value); err != nil {
		return zero, Permanentf("The recorded result of step '%s' cannot be read as %T: %v", name, zero, err)
	}

	return value, nil
}

// Sleep waits for d. A sleep of 10 seconds or less waits in the worker; a longer one returns an
// error that wraps ErrSuspended: return it, and the occurrence is sent again when the time is up,
// without holding the worker in the meantime.
func (j *Job) Sleep(ctx context.Context, d time.Duration) error {
	return j.durable().sleepFor(ctx, d)
}

// WaitForEvent suspends the occurrence until an event named name arrives (POST
// /api/v1/workflows/events) or timeout passes. correlation, when not empty, accepts only events
// with that correlation. The first call returns an error that wraps ErrSuspended: return it. When
// the occurrence is resumed, the call returns the event, or one with Received false when the wait
// timed out.
func (j *Job) WaitForEvent(ctx context.Context, name string, timeout time.Duration, correlation string) (*DurableEvent, error) {
	return j.durable().waitForEvent(name, timeout, correlation)
}
