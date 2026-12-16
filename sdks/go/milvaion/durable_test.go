package milvaion

import (
	"context"
	"encoding/json"
	"errors"
	"strings"
	"sync"
	"testing"
	"time"
)

// orderJob mirrors the .NET OrderJob test: a step, a long sleep, an event wait and another step.
type orderJob struct {
	mu        sync.Mutex
	chargeRun int
	shipRuns  int
	charged   int
	approval  *DurableEvent
}

func (o *orderJob) handler(ctx context.Context, job *Job) (any, error) {
	charged, err := Step(ctx, job, "charge", func(context.Context) (int, error) {
		o.mu.Lock()
		o.chargeRun++
		o.mu.Unlock()

		return 42, nil
	})

	if err != nil {
		return nil, err
	}

	o.charged = charged

	if err := job.Sleep(ctx, time.Hour); err != nil {
		return nil, err
	}

	approval, err := job.WaitForEvent(ctx, "order.approved", 24*time.Hour, "order-1")

	if err != nil {
		return nil, err
	}

	o.approval = approval

	_, err = job.Step(ctx, "ship", func(context.Context) (any, error) {
		o.shipRuns++
		return nil, nil
	})

	return nil, err
}

func runDurable(t *testing.T, handler Handler, durable any) (*harness, *fakeDelivery) {
	t.Helper()

	h := newHarness(t, map[string]Handler{"TestJob": handler}, JobOptions{MaxRetries: 0})

	var fields map[string]any

	if durable != nil {
		fields = map[string]any{"Durable": durable}
	}

	d, f := newDelivery(fields, nil, false)
	h.proc.handle(d, h.consumer)

	return h, f
}

func statusBodies(h *harness) []map[string]any {
	var out []map[string]any

	for _, m := range h.pub.to(queueStatusUpdates) {
		out = append(out, m.body)
	}

	return out
}

func checkpointsOf(t *testing.T, status map[string]any) []map[string]any {
	t.Helper()

	durable, ok := status["durable"].(map[string]any)

	if !ok {
		t.Fatalf("status has no durable: %v", status)
	}

	var out []map[string]any

	for _, cp := range durable["checkpoints"].([]any) {
		out = append(out, cp.(map[string]any))
	}

	return out
}

func expectResume(t *testing.T, h *harness, want float64) {
	t.Helper()

	for _, s := range statusBodies(h) {
		if got, ok := s["resume"]; !ok || got != want {
			t.Fatalf("status %v: resume = %v, want %v", s["status"], got, want)
		}
	}
}

func past(d time.Duration) string { return time.Now().Add(-d).UTC().Format(time.RFC3339Nano) }

func TestDurableFirstRunRunsTheStepOnceAndSuspendsAtALongSleep(t *testing.T) {
	o := &orderJob{}
	h, f := runDurable(t, o.handler, nil)

	expectSettled(t, f, "ack")
	expectStatuses(t, h, StatusRunning, StatusRunning, StatusSuspended)
	expectResume(t, h, 0)

	if o.chargeRun != 1 || o.charged != 42 {
		t.Fatalf("charge runs = %d, charged = %d", o.chargeRun, o.charged)
	}

	statuses := statusBodies(h)

	// The finished step is reported right away with a Running status.
	reported := checkpointsOf(t, statuses[1])

	if len(reported) != 1 || reported[0]["name"] != "charge" || reported[0]["result"] != "42" || reported[0]["done"] != true || reported[0]["kind"] != float64(0) {
		t.Fatalf("checkpoint report = %v", reported)
	}

	suspended := statuses[2]
	durable := suspended["durable"].(map[string]any)
	all := checkpointsOf(t, suspended)

	if len(all) != 2 || all[1]["kind"] != float64(1) || all[1]["name"] != "sleep" || all[1]["done"] != false || all[1]["until"] == nil {
		t.Fatalf("suspension checkpoints = %v", all)
	}

	if durable["version"] != float64(1) || durable["suspendUntil"] != all[1]["until"] || durable["waitSeq"] != nil {
		t.Fatalf("suspension = %v", durable)
	}

	job := durable["job"].(map[string]any)

	if job["id"] != testJobID || job["jobNameInWorker"] != "TestJob" {
		t.Fatalf("job body sent back = %v", job)
	}

	if len(h.pub.deadLettered()) != 0 || len(h.pub.to(h.consumer.queue)) != 0 {
		t.Fatal("a suspended job must not be retried or dead-lettered")
	}
}

func TestDurableResumeReplaysFinishedStepsAndSuspendsAtTheEventWait(t *testing.T) {
	o := &orderJob{}
	h, f := runDurable(t, o.handler, map[string]any{
		"Version": 1,
		"Resume":  1,
		"Checkpoints": []map[string]any{
			{"Seq": 0, "Kind": 0, "Name": "charge", "Result": "42", "Done": true},
			{"seq": 1, "kind": 1, "name": "sleep", "until": past(time.Minute), "done": false},
		},
	})

	expectSettled(t, f, "ack")
	expectResume(t, h, 1)

	if o.chargeRun != 0 || o.charged != 42 {
		t.Fatalf("charge runs = %d, charged = %d; a replayed step must not run", o.chargeRun, o.charged)
	}

	// The sleep that is due is closed and reported, then the wait suspends.
	expectStatuses(t, h, StatusRunning, StatusRunning, StatusSuspended)

	final := h.pub.lastStatus()
	durable := final["durable"].(map[string]any)

	if durable["waitSeq"] != float64(2) {
		t.Fatalf("waitSeq = %v", durable["waitSeq"])
	}

	all := checkpointsOf(t, final)
	wait := all[len(all)-1]

	if wait["kind"] != float64(2) || wait["name"] != "order.approved" || wait["correlation"] != "order-1" || wait["done"] != false {
		t.Fatalf("wait checkpoint = %v", wait)
	}

	job := durable["job"].(map[string]any)

	for key := range job {
		if strings.EqualFold(key, "durable") {
			t.Fatalf("the job body sent back still has %q: %v", key, job)
		}
	}
}

func TestDurableEventResumesWithItsPayloadAndFinishesTheJob(t *testing.T) {
	o := &orderJob{}
	h, f := runDurable(t, o.handler, map[string]any{
		"version": 1,
		"resume":  2,
		"checkpoints": []map[string]any{
			{"seq": 0, "kind": 0, "name": "charge", "result": "42", "done": true},
			{"seq": 1, "kind": 1, "name": "sleep", "until": past(time.Hour), "done": true},
			{"seq": 2, "kind": 2, "name": "order.approved", "correlation": "order-1", "result": `{"by":"ayse"}`, "done": true},
		},
	})

	expectSettled(t, f, "ack")
	expectResume(t, h, 2)

	if got := h.pub.lastStatus()["status"]; got != float64(StatusCompleted) {
		t.Fatalf("final status = %v", got)
	}

	if o.approval == nil || !o.approval.Received || o.shipRuns != 1 {
		t.Fatalf("approval = %+v, ship runs = %d", o.approval, o.shipRuns)
	}

	var payload struct{ By string }

	if err := o.approval.Bind(&payload); err != nil || payload.By != "ayse" {
		t.Fatalf("payload = %+v, err = %v", payload, err)
	}
}

func TestDurableTimedOutEventResumesWithoutTheEvent(t *testing.T) {
	o := &orderJob{}
	h, _ := runDurable(t, o.handler, map[string]any{
		"version": 1,
		"resume":  2,
		"checkpoints": []map[string]any{
			{"seq": 0, "kind": 0, "name": "charge", "result": "42", "done": true},
			{"seq": 1, "kind": 1, "name": "sleep", "done": true},
			{"seq": 2, "kind": 2, "name": "order.approved", "correlation": "order-1", "done": true, "timedOut": true},
		},
	})

	if got := h.pub.lastStatus()["status"]; got != float64(StatusCompleted) {
		t.Fatalf("final status = %v", got)
	}

	if o.approval == nil || o.approval.Received || o.approval.Payload != nil {
		t.Fatalf("approval = %+v", o.approval)
	}
}

func TestDurableDeadlineTheAPIHasNotClosedTimesOutInTheWorker(t *testing.T) {
	o := &orderJob{}
	h, _ := runDurable(t, o.handler, map[string]any{
		"version": 1,
		"resume":  2,
		"checkpoints": []map[string]any{
			{"seq": 0, "kind": 0, "name": "charge", "result": "42", "done": true},
			{"seq": 1, "kind": 1, "name": "sleep", "done": true},
			{"seq": 2, "kind": 2, "name": "order.approved", "correlation": "order-1", "until": past(time.Second)},
		},
	})

	expectStatuses(t, h, StatusRunning, StatusRunning, StatusRunning, StatusCompleted)

	if o.approval == nil || o.approval.Received {
		t.Fatalf("approval = %+v", o.approval)
	}

	timedOut := checkpointsOf(t, statusBodies(h)[1])[0]

	if timedOut["seq"] != float64(2) || timedOut["done"] != true || timedOut["timedOut"] != true {
		t.Fatalf("timed-out checkpoint = %v", timedOut)
	}
}

func TestDurableCrashAfterAStepDoesNotRunTheStepAgain(t *testing.T) {
	// The worker died after it reported the charge step; the occurrence is sent again with that checkpoint.
	o := &orderJob{}
	h, _ := runDurable(t, o.handler, map[string]any{
		"version":     1,
		"resume":      1,
		"checkpoints": []map[string]any{{"seq": 0, "kind": 0, "name": "charge", "result": "7", "done": true}},
	})

	if o.chargeRun != 0 || o.charged != 7 {
		t.Fatalf("charge runs = %d, charged = %d", o.chargeRun, o.charged)
	}

	if got := h.pub.lastStatus()["status"]; got != float64(StatusSuspended) {
		t.Fatalf("final status = %v", got)
	}
}

func TestDurableChangedCodeFailsPermanentlyWithAClearError(t *testing.T) {
	o := &orderJob{}
	h, f := runDurable(t, o.handler, map[string]any{
		"version":     1,
		"resume":      1,
		"checkpoints": []map[string]any{{"seq": 0, "kind": 0, "name": "reserve", "result": "1", "done": true}},
	})

	expectSettled(t, f, "ack")

	final := h.pub.lastStatus()
	exception, _ := final["exception"].(string)

	if final["status"] != float64(StatusFailed) || !strings.HasPrefix(exception, permanentPrefix) ||
		!strings.Contains(exception, "Durable replay does not match at position 0: the code called step 'charge', but the occurrence recorded step 'reserve' there.") {
		t.Fatalf("final status = %v", final)
	}

	if len(h.pub.deadLettered()) != 1 {
		t.Fatal("a mismatch goes to the dead letter queue")
	}

	if o.chargeRun != 0 {
		t.Fatal("the step must not run on a mismatch")
	}
}

func TestDurableRecordedResultOfAnotherTypeFailsPermanently(t *testing.T) {
	o := &orderJob{}
	h, _ := runDurable(t, o.handler, map[string]any{
		"version":     1,
		"resume":      1,
		"checkpoints": []map[string]any{{"seq": 0, "kind": 0, "name": "charge", "result": `"not a number"`, "done": true}},
	})

	exception, _ := h.pub.lastStatus()["exception"].(string)

	if !strings.HasPrefix(exception, permanentPrefix) || !strings.Contains(exception, "cannot be read as int") {
		t.Fatalf("exception = %q", exception)
	}
}

func TestDurableNewerProtocolFailsPermanently(t *testing.T) {
	ran := false
	h, _ := runDurable(t, func(context.Context, *Job) (any, error) { ran = true; return nil, nil }, map[string]any{"version": 2, "resume": 1})

	exception, _ := h.pub.lastStatus()["exception"].(string)

	if ran || !strings.HasPrefix(exception, permanentPrefix) || !strings.Contains(exception, "Upgrade the worker SDK.") {
		t.Fatalf("ran = %v, exception = %q", ran, exception)
	}

	if len(h.pub.deadLettered()) != 1 {
		t.Fatal("a newer protocol goes to the dead letter queue")
	}

	expectResume(t, h, 1)
}

func TestDurableIgnoredSuspensionStillSuspends(t *testing.T) {
	afterRuns := 0
	var second error

	h, f := runDurable(t, func(ctx context.Context, job *Job) (any, error) {
		_ = job.Sleep(ctx, time.Hour) // swallowed

		_, second = job.Step(ctx, "after", func(context.Context) (any, error) { afterRuns++; return 1, nil })

		return "done", nil
	}, nil)

	expectSettled(t, f, "ack")

	if got := h.pub.lastStatus()["status"]; got != float64(StatusSuspended) {
		t.Fatalf("final status = %v", got)
	}

	if afterRuns != 0 || !errors.Is(second, ErrSuspended) {
		t.Fatalf("after runs = %d, second error = %v", afterRuns, second)
	}
}

func TestDurableShortSleepWaitsInTheWorker(t *testing.T) {
	h, _ := runDurable(t, func(ctx context.Context, job *Job) (any, error) {
		return nil, job.Sleep(ctx, 20*time.Millisecond)
	}, nil)

	expectStatuses(t, h, StatusRunning, StatusRunning, StatusCompleted)

	if len(h.sleeps) != 1 || h.sleeps[0] != 20*time.Millisecond {
		t.Fatalf("sleeps = %v", h.sleeps)
	}

	if cp := checkpointsOf(t, statusBodies(h)[1])[0]; cp["kind"] != float64(1) || cp["done"] != true {
		t.Fatalf("sleep checkpoint = %v", cp)
	}
}

func TestDurableParallelCallsAreRefused(t *testing.T) {
	job := &Job{}
	gate := make(chan struct{})
	entered := make(chan struct{})
	done := make(chan error, 1)

	go func() {
		_, err := job.Step(context.Background(), "a", func(context.Context) (any, error) {
			close(entered)
			<-gate
			return 1, nil
		})
		done <- err
	}()

	<-entered

	_, err := job.Step(context.Background(), "b", func(context.Context) (any, error) { return 2, nil })
	close(gate)

	if err == nil || !strings.Contains(err.Error(), "must not run in parallel") {
		t.Fatalf("second call error = %v", err)
	}

	if err := <-done; err != nil {
		t.Fatalf("first call error = %v", err)
	}
}

func TestDurableAtMost1000Calls(t *testing.T) {
	job := &Job{}

	for i := 0; i < durableMaxCheckpoints; i++ {
		if _, err := job.Step(context.Background(), "s", func(context.Context) (any, error) { return i, nil }); err != nil {
			t.Fatalf("call %d: %v", i, err)
		}
	}

	_, err := job.Step(context.Background(), "s", func(context.Context) (any, error) { return 0, nil })

	if !IsPermanent(err) || !strings.Contains(err.Error(), "at most 1000 durable calls") {
		t.Fatalf("call 1001: %v", err)
	}
}

func TestDurableStepResultLimit(t *testing.T) {
	job := &Job{}
	_, err := job.Step(context.Background(), "big", func(context.Context) (any, error) { return strings.Repeat("x", durableMaxResultLength), nil })

	if !IsPermanent(err) || !strings.Contains(err.Error(), "262144") {
		t.Fatalf("err = %v", err)
	}
}

func TestDurableDuplicateDeliveryOfTheSameResumeReplaysTheSameWay(t *testing.T) {
	o := &orderJob{}
	h, _ := runDurable(t, o.handler, nil)
	report := h.pub.lastStatus()["durable"].(map[string]any)
	state := map[string]any{"version": 1, "resume": 1, "checkpoints": report["checkpoints"]}

	// The sleep is still running, so both deliveries suspend at it again.
	a, _ := runDurable(t, o.handler, state)
	b, _ := runDurable(t, o.handler, state)

	if o.chargeRun != 1 {
		t.Fatalf("charge runs = %d", o.chargeRun)
	}

	ua := a.pub.lastStatus()["durable"].(map[string]any)["suspendUntil"]
	ub := b.pub.lastStatus()["durable"].(map[string]any)["suspendUntil"]

	if ua == nil || ua != ub || ua != report["suspendUntil"] {
		t.Fatalf("suspendUntil = %v, %v, first run %v", ua, ub, report["suspendUntil"])
	}
}

func TestDurableJobBodyLeavesOutTheOldDurableState(t *testing.T) {
	body := []byte(`{"id":"0193b7a4-0000-7000-8000-000000000001","jobNameInWorker":"OrderJob","Durable":{"resume":1,"checkpoints":[]},"jobData":"{}"}`)

	var job map[string]any

	if err := json.Unmarshal(durableJobBody(body), &job); err != nil {
		t.Fatal(err)
	}

	if job["jobNameInWorker"] != "OrderJob" || job["jobData"] != "{}" {
		t.Fatalf("job = %v", job)
	}

	if _, ok := job["Durable"]; ok {
		t.Fatal("the old durable state must be left out")
	}
}

func TestDurableStateReadsTimesWithoutAZone(t *testing.T) {
	state, err := parseDurableState([]byte(`{"id":"x","DURABLE":{"Version":1,"Resume":3,"Checkpoints":[{"Seq":0,"Kind":"Sleep","Name":"sleep","Until":"2026-12-17T09:00:00","Done":false}]}}`))

	if err != nil || state == nil || state.Resume != 3 || len(state.Checkpoints) != 1 {
		t.Fatalf("state = %+v, err = %v", state, err)
	}

	cp := state.Checkpoints[0]

	if cp.Kind != durableSleep || cp.Until == nil || !cp.Until.Equal(time.Date(2026, 12, 17, 9, 0, 0, 0, time.UTC)) {
		t.Fatalf("checkpoint = %+v", cp)
	}
}

func TestDurableSuspendedErrorIsNotPermanent(t *testing.T) {
	err := error(&SuspendedError{Until: time.Now(), Reason: "x"})

	if IsPermanent(err) || !errors.Is(err, ErrSuspended) {
		t.Fatal("a suspension is not a permanent failure")
	}
}
