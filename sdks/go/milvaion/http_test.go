package milvaion

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"log/slog"
	"net/http"
	"net/http/httptest"
	"os"
	"strings"
	"sync"
	"testing"
	"time"
)

const testAPIKey = "test-key-5f2c9d"

type gatewayRequest struct {
	path   string
	query  string
	apiKey string
}

// fakeGateway is an in-process stand-in for the API's worker gateway.
type fakeGateway struct {
	t   *testing.T
	srv *httptest.Server

	mu            sync.Mutex
	queue         []gatewayJob
	nextID        int64
	requests      []gatewayRequest
	registrations int
	heartbeats    int
	renewals      int
	settles       []gatewaySettleRequest
	statuses      []statusUpdateMessage
	logs          []workerLogMessage
	logWorkerIDs  []string
	cancel        map[string]bool
	conflicts     int // next settles answered 409
	leaseFailures int // next leases answered 503
	leaseSeconds  int
	jobs          map[int64]gatewayJob
	leases        []gatewayLeaseRequest
	renews        []gatewayRenewRequest
	// onRenew, when set, answers the lost message ids of a renew request; it runs without g.mu held.
	onRenew func(gatewayRenewRequest) []int64
}

func newFakeGateway(t *testing.T) *fakeGateway {
	g := &fakeGateway{t: t, cancel: map[string]bool{}, leaseSeconds: 30, jobs: map[int64]gatewayJob{}}
	g.srv = httptest.NewServer(http.HandlerFunc(g.serve))
	t.Cleanup(g.srv.Close)

	return g
}

func (g *fakeGateway) baseURL() string { return g.srv.URL + "/base" }

func (g *fakeGateway) serve(w http.ResponseWriter, r *http.Request) {
	path, ok := strings.CutPrefix(r.URL.Path, "/base/api/v1/worker-gateway/")

	if !ok {
		http.NotFound(w, r)
		return
	}

	body, _ := io.ReadAll(r.Body)

	g.mu.Lock()
	g.requests = append(g.requests, gatewayRequest{path: path, query: r.URL.RawQuery, apiKey: r.Header.Get("X-ApiKey")})
	g.mu.Unlock()

	if r.Header.Get("X-ApiKey") != testAPIKey {
		reply(w, http.StatusUnauthorized, map[string]any{"message": "bad key"})
		return
	}

	switch path {
	case "ping":
		reply(w, 200, map[string]any{"accepted": 0})
	case "register":
		g.mu.Lock()
		g.registrations++
		g.mu.Unlock()
		reply(w, 200, map[string]any{"accepted": 1})
	case "heartbeat":
		g.mu.Lock()
		g.heartbeats++
		g.mu.Unlock()
		reply(w, 200, map[string]any{"accepted": 1})
	case "lease":
		g.lease(w, r, body)
	case "renew":
		var request gatewayRenewRequest
		_ = json.Unmarshal(body, &request)
		g.mu.Lock()
		g.renewals++
		g.renews = append(g.renews, request)
		onRenew := g.onRenew
		g.mu.Unlock()

		lost := []int64{}

		if onRenew != nil {
			lost = append(lost, onRenew(request)...)
		}

		reply(w, 200, map[string]any{"renewed": len(request.Leases) - len(lost), "lost": lost})
	case "settle":
		var request gatewaySettleRequest

		if err := json.Unmarshal(body, &request); err != nil {
			g.t.Errorf("settle body: %v", err)
		}

		g.mu.Lock()
		g.settles = append(g.settles, request)
		conflict := g.conflicts > 0

		if conflict {
			g.conflicts--
		}

		g.mu.Unlock()

		if conflict {
			reply(w, http.StatusConflict, map[string]any{"message": "The lease is not held."})
			return
		}

		reply(w, 200, map[string]any{"accepted": 1})
	case "status":
		var message statusUpdateMessage
		_ = json.Unmarshal(body, &message)
		g.mu.Lock()
		g.statuses = append(g.statuses, message)
		g.mu.Unlock()
		reply(w, 200, map[string]any{"accepted": 1})
	case "logs":
		var batch workerLogBatchMessage
		_ = json.Unmarshal(body, &batch)

		if len(batch.Logs) > 1000 {
			reply(w, 400, map[string]any{"message": "too many logs"})
			return
		}

		g.mu.Lock()
		g.logs = append(g.logs, batch.Logs...)
		g.logWorkerIDs = append(g.logWorkerIDs, r.URL.Query().Get("workerId"))
		g.mu.Unlock()
		reply(w, 200, map[string]any{"accepted": len(batch.Logs)})
	case "cancellations":
		g.cancellations(w, r, body)
	default:
		http.NotFound(w, r)
	}
}

func (g *fakeGateway) lease(w http.ResponseWriter, r *http.Request, body []byte) {
	var request gatewayLeaseRequest
	_ = json.Unmarshal(body, &request)

	g.mu.Lock()
	g.leases = append(g.leases, request)
	fail := g.leaseFailures > 0

	if fail {
		g.leaseFailures--
	}

	g.mu.Unlock()

	if fail {
		reply(w, http.StatusServiceUnavailable, map[string]any{"message": "unavailable"})
		return
	}

	deadline := time.Now().Add(min(time.Duration(request.WaitSeconds)*time.Second, 300*time.Millisecond))

	for {
		g.mu.Lock()
		n := min(request.MaxJobs, len(g.queue))
		jobs := append([]gatewayJob{}, g.queue[:n]...)
		g.queue = g.queue[n:]
		seconds := g.leaseSeconds
		g.mu.Unlock()

		if len(jobs) > 0 || time.Now().After(deadline) {
			reply(w, 200, gatewayLeaseResponse{LeaseSeconds: seconds, Jobs: jobs})
			return
		}

		select {
		case <-r.Context().Done():
			return
		case <-time.After(20 * time.Millisecond):
		}
	}
}

func (g *fakeGateway) cancellations(w http.ResponseWriter, r *http.Request, body []byte) {
	var request gatewayCancellationRequest
	_ = json.Unmarshal(body, &request)

	deadline := time.Now().Add(min(time.Duration(request.WaitSeconds)*time.Second, 200*time.Millisecond))

	for {
		var cancelled []string

		g.mu.Lock()

		for _, id := range request.OccurrenceIDs {
			if g.cancel[strings.ToLower(id)] {
				delete(g.cancel, strings.ToLower(id))
				cancelled = append(cancelled, id)
			}
		}

		g.mu.Unlock()

		if len(cancelled) > 0 || time.Now().After(deadline) {
			reply(w, 200, gatewayCancellationResponse{OccurrenceIDs: append([]string{}, cancelled...)})
			return
		}

		select {
		case <-r.Context().Done():
			return
		case <-time.After(20 * time.Millisecond):
		}
	}
}

func reply(w http.ResponseWriter, status int, value any) {
	w.Header().Set("Content-Type", "application/json")
	w.WriteHeader(status)
	_ = json.NewEncoder(w).Encode(value)
}

// enqueue adds a job and returns its occurrence id.
func (g *fakeGateway) enqueue(jobName string, retryCount int) (int64, string) {
	g.mu.Lock()
	defer g.mu.Unlock()

	g.nextID++
	occurrenceID := newGUID()
	body, _ := json.Marshal(map[string]any{"id": newGUID(), "jobNameInWorker": jobName, "jobData": `{"n":1}`})

	job := gatewayJob{ID: g.nextID, LeaseID: newGUID(), OccurrenceID: occurrenceID, RetryCount: retryCount, Body: string(body)}
	g.jobs[job.ID] = job
	g.queue = append(g.queue, job)

	return g.nextID, occurrenceID
}

// leaseOf is the lease id the gateway last handed out for a message.
func (g *fakeGateway) leaseOf(id int64) string {
	g.mu.Lock()
	defer g.mu.Unlock()

	return g.jobs[id].LeaseID
}

// redeliver hands a job out again under a new lease, as the gateway does once its lease expired, and
// returns the new lease id.
func (g *fakeGateway) redeliver(id int64) string {
	g.mu.Lock()
	defer g.mu.Unlock()

	job := g.jobs[id]
	job.LeaseID = newGUID()
	job.Redelivered = true
	g.jobs[id] = job
	g.queue = append(g.queue, job)

	return job.LeaseID
}

func (g *fakeGateway) settlesOf(id int64) []gatewaySettleRequest {
	g.mu.Lock()
	defer g.mu.Unlock()

	var list []gatewaySettleRequest

	for _, s := range g.settles {
		if s.ID == id {
			list = append(list, s)
		}
	}

	return list
}

func (g *fakeGateway) statusesOf(occurrenceID string) []Status {
	g.mu.Lock()
	defer g.mu.Unlock()

	var list []Status

	for _, s := range g.statuses {
		if strings.EqualFold(s.OccurrenceID, occurrenceID) {
			list = append(list, s.Status)
		}
	}

	return list
}

func (g *fakeGateway) waitSettle(id int64) gatewaySettleRequest {
	g.t.Helper()

	waitUntil(g.t, 10*time.Second, fmt.Sprintf("settle of message %d", id), func() bool { return len(g.settlesOf(id)) > 0 })

	return g.settlesOf(id)[0]
}

func waitUntil(t *testing.T, timeout time.Duration, what string, done func() bool) {
	t.Helper()

	deadline := time.Now().Add(timeout)

	for !done() {
		if time.Now().After(deadline) {
			t.Fatalf("timed out waiting for %s", what)
		}

		time.Sleep(20 * time.Millisecond)
	}
}

type syncBuffer struct {
	mu  sync.Mutex
	buf bytes.Buffer
}

func (b *syncBuffer) Write(p []byte) (int, error) {
	b.mu.Lock()
	defer b.mu.Unlock()

	return b.buf.Write(p)
}

func (b *syncBuffer) String() string {
	b.mu.Lock()
	defer b.mu.Unlock()

	return b.buf.String()
}

type httpFixture struct {
	gw     *fakeGateway
	worker *Worker
	logs   *syncBuffer
	stop   func() error
}

func startHTTPWorker(t *testing.T, gw *fakeGateway, handler Handler, jobOptions JobOptions, configure func(*Options)) *httpFixture {
	t.Helper()

	logs := &syncBuffer{}
	var out io.Writer = logs

	if testing.Verbose() {
		out = io.MultiWriter(logs, os.Stderr)
	}

	options := Options{
		WorkerID:  "go-http-worker",
		Transport: "http",
		HTTP:      HTTPOptions{BaseURL: gw.baseURL(), APIKey: testAPIKey, LeaseWait: time.Second, RequestTimeout: 5 * time.Second},
		// Unreachable: the HTTP transport must not touch them.
		RabbitMQURL:          "amqp://guest:guest@127.0.0.1:1/",
		RedisURL:             "redis://127.0.0.1:1",
		MaxParallelJobs:      4,
		HeartbeatInterval:    200 * time.Millisecond,
		JobHeartbeatInterval: 100 * time.Millisecond,
		ShutdownTimeout:      2 * time.Second,
		StartupTimeout:       5 * time.Second,
		Logger:               slog.New(slog.NewTextHandler(out, &slog.HandlerOptions{Level: slog.LevelDebug})),
	}

	if configure != nil {
		configure(&options)
	}

	worker, err := NewWorker(options)

	if err != nil {
		t.Fatal(err)
	}

	if err := worker.Handle("TestJob", handler, jobOptions); err != nil {
		t.Fatal(err)
	}

	transport := worker.broker.(*httpTransport)
	transport.errorDelay = 100 * time.Millisecond
	transport.minPollTime = 50 * time.Millisecond
	transport.renewStep = 50 * time.Millisecond
	transport.cancellationWait = 1
	transport.client.retryDelay = 50 * time.Millisecond

	ctx, cancel := context.WithCancel(context.Background())
	done := make(chan error, 1)

	go func() { done <- worker.Run(ctx) }()

	var once sync.Once
	var result error

	stop := func() error {
		once.Do(func() {
			cancel()

			select {
			case result = <-done:
			case <-time.After(15 * time.Second):
				result = errors.New("worker did not stop")
			}
		})

		return result
	}

	t.Cleanup(func() {
		if err := stop(); err != nil {
			t.Error(err)
		}

		if strings.Contains(logs.String(), testAPIKey) {
			t.Error("the API key appears in the worker's log output")
		}
	})

	waitUntil(t, 5*time.Second, "registration", func() bool {
		gw.mu.Lock()
		defer gw.mu.Unlock()

		return gw.registrations > 0
	})

	return &httpFixture{gw: gw, worker: worker, logs: logs, stop: stop}
}

func TestHTTPCompletesJob(t *testing.T) {
	gw := newFakeGateway(t)
	f := startHTTPWorker(t, gw, func(_ context.Context, job *Job) (any, error) {
		job.Log("hello from the http transport", nil)
		return map[string]any{"ok": true}, nil
	}, JobOptions{}, nil)

	id, occurrenceID := gw.enqueue("TestJob", 0)
	settle := gw.waitSettle(id)

	if settle.Settlement != settleAck || settle.WorkerID != "go-http-worker" || settle.LeaseID == "" {
		t.Fatalf("settle = %+v, want an ack of the lease", settle)
	}

	statuses := gw.statusesOf(occurrenceID)

	if len(statuses) < 2 || statuses[0] != StatusRunning || statuses[len(statuses)-1] != StatusCompleted {
		t.Fatalf("statuses = %v, want Running ... Completed", statuses)
	}

	waitUntil(t, 5*time.Second, "job log", func() bool {
		gw.mu.Lock()
		defer gw.mu.Unlock()

		for _, l := range gw.logs {
			if l.Log.Message == "hello from the http transport" && strings.EqualFold(l.OccurrenceID, occurrenceID) {
				return true
			}
		}

		return false
	})

	waitUntil(t, 5*time.Second, "heartbeat", func() bool {
		gw.mu.Lock()
		defer gw.mu.Unlock()

		return gw.heartbeats > 0
	})

	if err := f.stop(); err != nil {
		t.Fatal(err)
	}

	gw.mu.Lock()
	defer gw.mu.Unlock()

	for _, workerID := range gw.logWorkerIDs {
		if workerID != "go-http-worker" {
			t.Errorf("logs posted with workerId=%q", workerID)
		}
	}

	paths := map[string]bool{}

	for _, r := range gw.requests {
		paths[r.path] = true

		if r.apiKey != testAPIKey {
			t.Errorf("request to %s carried X-ApiKey %q", r.path, r.apiKey)
		}

		if strings.Contains(r.query, testAPIKey) {
			t.Errorf("the API key is in the query of %s", r.path)
		}
	}

	for _, want := range []string{"register", "heartbeat", "lease", "settle", "status", "logs", "cancellations"} {
		if !paths[want] {
			t.Errorf("no request to %s; got %v", want, paths)
		}
	}
}

func TestHTTPFailedJobIsSettledAsRetry(t *testing.T) {
	gw := newFakeGateway(t)
	startHTTPWorker(t, gw, func(context.Context, *Job) (any, error) {
		return nil, errors.New("transient")
	}, JobOptions{MaxRetries: 3, BaseRetryDelay: 2 * time.Second}, nil)

	id, _ := gw.enqueue("TestJob", 1)
	settle := gw.waitSettle(id)

	// Attempt 2 failed: retry 2 of 3 after 2s * 2^1.
	if settle.Settlement != settleRetry || settle.RetryCount != 2 || settle.MaxRetries != 3 || settle.DelaySeconds != 4 {
		t.Fatalf("settle = %+v, want retry 2/3 after 4s", settle)
	}
}

func TestHTTPLastRetryIsDeadLettered(t *testing.T) {
	gw := newFakeGateway(t)
	startHTTPWorker(t, gw, func(context.Context, *Job) (any, error) {
		return nil, errors.New("still broken")
	}, JobOptions{MaxRetries: 2}, nil)

	id, occurrenceID := gw.enqueue("TestJob", 2)
	settle := gw.waitSettle(id)

	if settle.Settlement != settleDeadLetter || settle.RetryCount != 2 || settle.MaxRetries != 2 || settle.Status != StatusFailed ||
		!strings.Contains(settle.Exception, "Max retries (2) exceeded") {
		t.Fatalf("settle = %+v, want a dead letter after 2 retries", settle)
	}

	if len(gw.settlesOf(id)) != 1 {
		t.Fatalf("settled %d times, want once", len(gw.settlesOf(id)))
	}

	if statuses := gw.statusesOf(occurrenceID); statuses[len(statuses)-1] != StatusFailed {
		t.Fatalf("statuses = %v, want Failed last", statuses)
	}
}

func TestHTTPPermanentErrorIsDeadLettered(t *testing.T) {
	gw := newFakeGateway(t)
	startHTTPWorker(t, gw, func(context.Context, *Job) (any, error) {
		return nil, Permanentf("bad job data")
	}, JobOptions{MaxRetries: 5}, nil)

	id, _ := gw.enqueue("TestJob", 0)
	settle := gw.waitSettle(id)

	if settle.Settlement != settleDeadLetter || settle.MaxRetries != 0 || settle.Status != StatusFailed || !strings.HasPrefix(settle.Exception, permanentPrefix) {
		t.Fatalf("settle = %+v, want a permanent dead letter", settle)
	}
}

func TestHTTPUnknownJobIsDeadLettered(t *testing.T) {
	gw := newFakeGateway(t)
	startHTTPWorker(t, gw, func(context.Context, *Job) (any, error) { return nil, nil }, JobOptions{}, nil)

	id, _ := gw.enqueue("NoSuchJob", 0)
	settle := gw.waitSettle(id)

	if settle.Settlement != settleDeadLetter || !strings.Contains(settle.Exception, "NoSuchJob") {
		t.Fatalf("settle = %+v, want a dead letter of the unknown job", settle)
	}
}

func TestHTTPConflictAndGatewayErrorsDoNotStopTheWorker(t *testing.T) {
	gw := newFakeGateway(t)
	gw.conflicts = 1
	gw.leaseFailures = 2

	f := startHTTPWorker(t, gw, func(context.Context, *Job) (any, error) { return "done", nil }, JobOptions{}, nil)

	first, _ := gw.enqueue("TestJob", 0)

	if settle := gw.waitSettle(first); settle.Settlement != settleAck {
		t.Fatalf("first settle = %+v", settle)
	}

	// Answered 409; the worker goes on.
	second, _ := gw.enqueue("TestJob", 0)

	if settle := gw.waitSettle(second); settle.Settlement != settleAck {
		t.Fatalf("second settle = %+v", settle)
	}

	if len(gw.settlesOf(first)) != 1 {
		t.Fatalf("a 409 must not be retried; settled %d times", len(gw.settlesOf(first)))
	}

	if !strings.Contains(f.logs.String(), "lease had been lost") {
		t.Errorf("the 409 was not logged:\n%s", f.logs.String())
	}

	if !strings.Contains(f.logs.String(), "could not lease jobs") {
		t.Errorf("the failed leases were not logged")
	}
}

func TestHTTPCancellationStopsRunningJob(t *testing.T) {
	gw := newFakeGateway(t)
	startHTTPWorker(t, gw, func(ctx context.Context, _ *Job) (any, error) {
		select {
		case <-ctx.Done():
			return nil, context.Cause(ctx)
		case <-time.After(20 * time.Second):
			return "finished", nil
		}
	}, JobOptions{}, nil)

	id, occurrenceID := gw.enqueue("TestJob", 0)

	waitUntil(t, 5*time.Second, "job start", func() bool { return len(gw.statusesOf(occurrenceID)) > 0 })

	gw.mu.Lock()
	gw.cancel[strings.ToLower(occurrenceID)] = true
	gw.mu.Unlock()

	settle := gw.waitSettle(id)

	if settle.Settlement != settleAck {
		t.Fatalf("settle = %+v, want ack of the cancelled job", settle)
	}

	statuses := gw.statusesOf(occurrenceID)

	if statuses[len(statuses)-1] != StatusCancelled {
		t.Fatalf("statuses = %v, want Cancelled last", statuses)
	}
}

// heldLease is the lease id the transport holds for a message, or "" when it holds none.
func heldLease(f *httpFixture, id int64) string {
	transport := f.worker.broker.(*httpTransport)

	transport.mu.Lock()
	defer transport.mu.Unlock()

	if d := transport.held[id]; d != nil {
		return d.leaseID()
	}

	return ""
}

func TestHTTPRedeliveryOfARunningJobTakesOverTheNewLease(t *testing.T) {
	gw := newFakeGateway(t)
	release := make(chan struct{})

	var mu sync.Mutex
	runs := map[string]int{}

	f := startHTTPWorker(t, gw, func(_ context.Context, job *Job) (any, error) {
		mu.Lock()
		runs[job.OccurrenceID]++
		mu.Unlock()

		if job.Scheduled.DisplayName == "quick" {
			return "quick", nil
		}

		<-release

		return "done", nil
	}, JobOptions{}, func(o *Options) { o.MaxParallelJobs = 2 })

	id, occurrenceID := gw.enqueue("TestJob", 0)

	waitUntil(t, 5*time.Second, "job start", func() bool { return len(gw.statusesOf(occurrenceID)) > 0 })

	newLease := gw.redeliver(id)

	waitUntil(t, 5*time.Second, "the running job to take over the new lease", func() bool { return heldLease(f, id) == newLease })

	// The slot taken for the redelivery is free again: with 2 slots, another job still runs beside the first.
	gw.mu.Lock()
	gw.nextID++
	quickID := gw.nextID
	quickBody, _ := json.Marshal(map[string]any{"id": newGUID(), "displayName": "quick", "jobNameInWorker": "TestJob"})
	gw.queue = append(gw.queue, gatewayJob{ID: quickID, LeaseID: newGUID(), OccurrenceID: newGUID(), Body: string(quickBody)})
	gw.mu.Unlock()

	if settle := gw.waitSettle(quickID); settle.Settlement != settleAck {
		t.Fatalf("settle of the other job = %+v", settle)
	}

	close(release)

	settle := gw.waitSettle(id)

	if settle.Settlement != settleAck || settle.LeaseID != newLease {
		t.Fatalf("settle = %+v, want an ack with the new lease %s", settle, newLease)
	}

	time.Sleep(200 * time.Millisecond)

	if n := len(gw.settlesOf(id)); n != 1 {
		t.Fatalf("settled %d times, want once", n)
	}

	mu.Lock()
	defer mu.Unlock()

	if runs[occurrenceID] != 1 {
		t.Fatalf("the job ran %d times, want once", runs[occurrenceID])
	}

	if !strings.Contains(f.logs.String(), "delivered again while it still runs") {
		t.Errorf("the redelivery was not logged")
	}
}

func TestHTTPLeaseRequestCarriesTheInstanceID(t *testing.T) {
	gw := newFakeGateway(t)
	f := startHTTPWorker(t, gw, func(context.Context, *Job) (any, error) { return nil, nil }, JobOptions{}, nil)

	waitUntil(t, 5*time.Second, "a lease request", func() bool {
		gw.mu.Lock()
		defer gw.mu.Unlock()

		return len(gw.leases) > 0
	})

	gw.mu.Lock()
	defer gw.mu.Unlock()

	if got := gw.leases[0].InstanceID; got == "" || got != f.worker.InstanceID() {
		t.Fatalf("lease instanceId = %q, want %q", got, f.worker.InstanceID())
	}
}

func TestHTTPLostLeaseCancelsTheRunWithoutSettling(t *testing.T) {
	gw := newFakeGateway(t)
	gw.leaseSeconds = 1
	causes := make(chan error, 1)

	f := startHTTPWorker(t, gw, func(ctx context.Context, _ *Job) (any, error) {
		<-ctx.Done()
		causes <- context.Cause(ctx)

		return nil, context.Cause(ctx)
	}, JobOptions{}, nil)

	id, occurrenceID := gw.enqueue("TestJob", 0)

	waitUntil(t, 5*time.Second, "job start", func() bool { return len(gw.statusesOf(occurrenceID)) > 0 })

	gw.mu.Lock()
	gw.onRenew = func(request gatewayRenewRequest) []int64 {
		for _, l := range request.Leases {
			if l.ID == id {
				return []int64{id}
			}
		}

		return nil
	}
	gw.mu.Unlock()

	select {
	case cause := <-causes:
		if !errors.Is(cause, ErrLeaseLost) {
			t.Fatalf("cause = %v, want ErrLeaseLost", cause)
		}
	case <-time.After(5 * time.Second):
		t.Fatal("the run was not cancelled after its lease was lost")
	}

	waitUntil(t, 5*time.Second, "the job to leave", func() bool { return heldLease(f, id) == "" })
	time.Sleep(300 * time.Millisecond)

	if settles := gw.settlesOf(id); len(settles) != 0 {
		t.Fatalf("settles = %+v, want none for a lost lease", settles)
	}

	for _, s := range gw.statusesOf(occurrenceID) {
		if s != StatusRunning {
			t.Fatalf("statuses = %v, want no final status for a lost lease", gw.statusesOf(occurrenceID))
		}
	}

	if !strings.Contains(f.logs.String(), fmt.Sprintf("Lost the lease of job message %d", id)) {
		t.Errorf("the lost lease was not logged")
	}
}

func TestHTTPLostLeaseThatWasTakenOverHereDoesNotCancel(t *testing.T) {
	gw := newFakeGateway(t)
	gw.leaseSeconds = 1
	release := make(chan struct{})
	cancelled := make(chan error, 1)

	f := startHTTPWorker(t, gw, func(ctx context.Context, _ *Job) (any, error) {
		select {
		case <-ctx.Done():
			cancelled <- context.Cause(ctx)
			return nil, context.Cause(ctx)
		case <-release:
			return "done", nil
		}
	}, JobOptions{}, nil)

	id, occurrenceID := gw.enqueue("TestJob", 0)
	oldLease := gw.leaseOf(id)

	waitUntil(t, 5*time.Second, "job start", func() bool { return len(gw.statusesOf(occurrenceID)) > 0 })

	var newLease string
	var once sync.Once

	gw.mu.Lock()
	gw.onRenew = func(request gatewayRenewRequest) []int64 {
		for _, l := range request.Leases {
			if l.ID != id || l.LeaseID != oldLease {
				continue
			}

			lost := []int64(nil)

			// While this renewal is answered, the job is handed out again and the running attempt takes
			// over the new lease; the old one is then reported lost.
			once.Do(func() {
				lease := gw.redeliver(id)

				gw.mu.Lock()
				newLease = lease
				gw.mu.Unlock()

				for deadline := time.Now().Add(5 * time.Second); time.Now().Before(deadline); time.Sleep(10 * time.Millisecond) {
					if heldLease(f, id) == lease {
						lost = []int64{id}
						return
					}
				}
			})

			return lost
		}

		return nil
	}
	gw.mu.Unlock()

	waitUntil(t, 5*time.Second, "the takeover of the new lease", func() bool {
		gw.mu.Lock()
		defer gw.mu.Unlock()

		return newLease != "" && heldLease(f, id) == newLease
	})

	// Let renewals with the new lease go through.
	time.Sleep(800 * time.Millisecond)

	select {
	case cause := <-cancelled:
		t.Fatalf("the run was cancelled (%v), but its lease had been taken over by this instance", cause)
	default:
	}

	close(release)

	settle := gw.waitSettle(id)

	if settle.Settlement != settleAck || settle.LeaseID != newLease {
		t.Fatalf("settle = %+v, want an ack with the new lease %s", settle, newLease)
	}
}

func TestHTTPRenewsLeasesWhileJobRuns(t *testing.T) {
	gw := newFakeGateway(t)
	gw.leaseSeconds = 1

	startHTTPWorker(t, gw, func(context.Context, *Job) (any, error) {
		time.Sleep(1200 * time.Millisecond)
		return nil, nil
	}, JobOptions{}, nil)

	id, _ := gw.enqueue("TestJob", 0)
	gw.waitSettle(id)

	gw.mu.Lock()
	defer gw.mu.Unlock()

	if gw.renewals < 2 {
		t.Fatalf("renewed %d times in 1.2s with 1s leases, want at least 2", gw.renewals)
	}
}

func TestHTTPShutdownRequeuesUnfinishedJob(t *testing.T) {
	gw := newFakeGateway(t)
	f := startHTTPWorker(t, gw, func(ctx context.Context, _ *Job) (any, error) {
		<-ctx.Done()
		return nil, context.Cause(ctx)
	}, JobOptions{}, func(o *Options) { o.ShutdownTimeout = 300 * time.Millisecond })

	id, occurrenceID := gw.enqueue("TestJob", 0)

	waitUntil(t, 5*time.Second, "job start", func() bool { return len(gw.statusesOf(occurrenceID)) > 0 })

	if err := f.stop(); err != nil {
		t.Fatal(err)
	}

	if settle := gw.waitSettle(id); settle.Settlement != settleRequeue {
		t.Fatalf("settle = %+v, want requeue", settle)
	}

	gw.mu.Lock()
	defer gw.mu.Unlock()

	if gw.heartbeats == 0 {
		t.Fatal("no heartbeat was sent")
	}
}

func TestHTTPTransportNeedsNoRedisOrBroker(t *testing.T) {
	worker, err := NewWorker(Options{
		WorkerID:    "w",
		Transport:   "HTTP",
		HTTP:        HTTPOptions{BaseURL: "http://localhost:5000", APIKey: "k"},
		RedisURL:    "redis://redis:6379",
		RabbitMQURL: "amqp://rabbit:5672/",
	})

	if err != nil {
		t.Fatal(err)
	}

	if _, ok := worker.broker.(*httpTransport); !ok {
		t.Fatalf("broker = %T, want *httpTransport", worker.broker)
	}

	if worker.amqp != nil || worker.opts.redisURL != "" {
		t.Fatalf("http mode must not use RabbitMQ or Redis: amqp=%v redis=%q", worker.amqp, worker.opts.redisURL)
	}

	// The worker tests above run with unreachable RabbitMQ and Redis addresses, so connecting to
	// either would have failed their startup.
}

func TestHTTPOptions(t *testing.T) {
	bad := []HTTPOptions{
		{APIKey: "k"},
		{BaseURL: "ftp://host", APIKey: "k"},
		{BaseURL: "localhost:5000", APIKey: "k"},
		{BaseURL: "https://host"},
	}

	for _, o := range bad {
		if _, err := resolveOptions(Options{WorkerID: "w", Transport: "http", HTTP: o}); err == nil {
			t.Errorf("options %+v were accepted", o)
		} else if o.APIKey != "" && strings.Contains(err.Error(), o.APIKey) {
			t.Errorf("error shows the key: %v", err)
		}
	}

	resolved, err := resolveOptions(Options{WorkerID: "w", Transport: "http", HTTP: HTTPOptions{BaseURL: "https://host/milvaion/", APIKey: "k"}})

	if err != nil {
		t.Fatal(err)
	}

	h := resolved.http

	if h.gatewayURL != "https://host/milvaion/api/v1/worker-gateway/" || h.requestTimeout != 30*time.Second || h.leaseWait != 20*time.Second {
		t.Fatalf("defaults = %+v", h)
	}

	for _, c := range []struct {
		in, want time.Duration
	}{{45 * time.Second, 30 * time.Second}, {-1, 0}, {5 * time.Second, 5 * time.Second}} {
		r, err := resolveHTTP(HTTPOptions{BaseURL: "http://h", APIKey: "k", LeaseWait: c.in})

		if err != nil || r.leaseWait != c.want {
			t.Errorf("LeaseWait %s resolved to %s (%v), want %s", c.in, r.leaseWait, err, c.want)
		}
	}
}

func TestHTTPOptionsFromEnv(t *testing.T) {
	t.Setenv("MILVAION_WORKER_ID", "env-worker")
	t.Setenv("MILVAION_TRANSPORT", "http")
	t.Setenv("MILVAION_BASE_URL", "http://api:8080")
	t.Setenv("MILVAION_API_KEY", "env-key")
	t.Setenv("MILVAION_HTTP_REQUEST_TIMEOUT_SECONDS", "12")
	t.Setenv("MILVAION_HTTP_LEASE_WAIT_SECONDS", "0")

	o, err := OptionsFromEnv(Options{})

	if err != nil {
		t.Fatal(err)
	}

	if o.Transport != "http" || o.HTTP.BaseURL != "http://api:8080" || o.HTTP.APIKey != "env-key" || o.HTTP.RequestTimeout != 12*time.Second || o.HTTP.LeaseWait >= 0 {
		t.Fatalf("options = %+v", o)
	}

	resolved, err := resolveOptions(o)

	if err != nil {
		t.Fatal(err)
	}

	if resolved.http.leaseWait != 0 || resolved.http.requestTimeout != 12*time.Second {
		t.Fatalf("resolved = %+v", resolved.http)
	}
}
