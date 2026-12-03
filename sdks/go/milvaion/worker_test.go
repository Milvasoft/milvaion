package milvaion

import (
	"context"
	"errors"
	"log/slog"
	"strings"
	"testing"
	"time"
)

type fakeKeys struct {
	missing map[string]bool
	err     error
	checks  [][]string
}

func (f *fakeKeys) exist(_ context.Context, keys ...string) (bool, error) {
	f.checks = append(f.checks, keys)

	if f.err != nil {
		return false, f.err
	}

	for _, key := range keys {
		if f.missing[key] {
			return false, nil
		}
	}

	return true, nil
}

func newForgottenCheckWorker(t *testing.T, keys *fakeKeys) (*Worker, *fakePublisher, *syncBuffer) {
	t.Helper()

	logs := &syncBuffer{}
	w, err := NewWorker(Options{
		WorkerID:          "go-worker",
		InstanceID:        "go-worker-abcd1234",
		RedisKeyPrefix:    "Test:",
		HeartbeatInterval: 15 * time.Second,
		Logger:            slog.New(slog.NewTextHandler(logs, nil)),
	})

	if err != nil {
		t.Fatal(err)
	}

	pub := &fakePublisher{}
	w.pub = pub
	w.keysExist = keys.exist
	// Due: the last check was one interval ago.
	w.lastForgottenCheck = time.Now().Add(-15 * time.Second)

	return w, pub, logs
}

func TestRegistersAgainWhenTheSchedulerForgotTheWorker(t *testing.T) {
	for _, missing := range []string{"Test:workers:go-worker", "Test:workers:go-worker:instances:go-worker-abcd1234"} {
		keys := &fakeKeys{missing: map[string]bool{missing: true}}
		w, pub, logs := newForgottenCheckWorker(t, keys)

		w.registerAgainIfForgotten()

		if len(keys.checks) != 1 || strings.Join(keys.checks[0], " ") != "Test:workers:go-worker Test:workers:go-worker:instances:go-worker-abcd1234" {
			t.Fatalf("checked keys %v", keys.checks)
		}

		registrations := pub.to(queueWorkerRegistration)

		if len(registrations) != 1 || registrations[0].body["instanceId"] != "go-worker-abcd1234" {
			t.Fatalf("missing %s: registrations = %+v, want one", missing, registrations)
		}

		if !strings.Contains(logs.String(), "does not know") {
			t.Errorf("missing %s: the new registration was not logged", missing)
		}
	}
}

func TestDoesNotRegisterAgainWhenTheSchedulerKnowsTheWorker(t *testing.T) {
	keys := &fakeKeys{}
	w, pub, _ := newForgottenCheckWorker(t, keys)

	w.registerAgainIfForgotten()

	if len(keys.checks) != 1 || len(pub.to(queueWorkerRegistration)) != 0 {
		t.Fatalf("checks = %v, registrations = %d; want one check and none", keys.checks, len(pub.to(queueWorkerRegistration)))
	}
}

func TestForgottenCheckRunsAtMostOnceAnInterval(t *testing.T) {
	keys := &fakeKeys{missing: map[string]bool{"Test:workers:go-worker": true}}
	w, pub, _ := newForgottenCheckWorker(t, keys)

	w.registerAgainIfForgotten()
	w.registerAgainIfForgotten()

	if len(keys.checks) != 1 || len(pub.to(queueWorkerRegistration)) != 1 {
		t.Fatalf("checks = %d, registrations = %d; want one of each", len(keys.checks), len(pub.to(queueWorkerRegistration)))
	}

	// Never more often than every 10s, even with a shorter heartbeat interval.
	w.opts.heartbeatInterval = time.Second
	w.lastForgottenCheck = time.Now().Add(-5 * time.Second)
	w.registerAgainIfForgotten()

	if len(keys.checks) != 1 {
		t.Fatalf("checked again after 5s: %d checks", len(keys.checks))
	}
}

func TestForgottenCheckIsSkippedWithoutRedis(t *testing.T) {
	keys := &fakeKeys{err: errors.New("redis: connection refused")}
	w, pub, logs := newForgottenCheckWorker(t, keys)

	w.registerAgainIfForgotten()

	if len(pub.to(queueWorkerRegistration)) != 0 || strings.Contains(logs.String(), "level=WARN") {
		t.Fatalf("an unreachable Redis must be skipped silently:\n%s", logs.String())
	}

	// Redis disabled: nothing to check.
	w.keysExist = nil
	w.lastForgottenCheck = time.Time{}
	w.registerAgainIfForgotten()

	if len(pub.to(queueWorkerRegistration)) != 0 {
		t.Fatal("registered without Redis")
	}
}
