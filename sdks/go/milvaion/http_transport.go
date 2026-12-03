package milvaion

import (
	"context"
	"encoding/json"
	"fmt"
	"log/slog"
	"math"
	"net/http"
	"strings"
	"sync"
	"sync/atomic"
	"time"
)

const (
	httpMaxJobsPerLease   = 20
	httpMaxRenewChunk     = 500
	httpMaxCancelIDs      = 1000
	httpCancellationWait  = 20
	httpDefaultLeaseSecs  = 60
	httpSettleTimeout     = 2 * time.Minute
	httpRegisterRetryWait = time.Second
)

// httpTransport runs a worker against the API's worker gateway (docs/portaldocs/37-worker-gateway.md).
// It leases jobs with long polls while the instance has free slots, renews the leases of running
// jobs, settles each job with the gateway and asks for cancellations with long polls. No broker and
// no Redis are used.
type httpTransport struct {
	w      *Worker
	client *gatewayClient
	logger *slog.Logger

	slots chan struct{} // one entry per running (or starting) job

	mu          sync.Mutex
	held        map[int64]*httpDelivery
	typeRunning map[string]int

	leaseSeconds    atomic.Int64
	heartbeatFailed atomic.Bool

	leaseCancel context.CancelFunc
	leaseDone   chan struct{}
	bgCancel    context.CancelFunc
	bgDone      sync.WaitGroup

	// Tunables; tests shorten them.
	errorDelay       time.Duration
	minPollTime      time.Duration
	renewStep        time.Duration
	cancellationWait int
}

// httpDelivery is a job leased from the gateway.
type httpDelivery struct {
	job     gatewayJob
	settled atomic.Bool

	// lease is the current lease id. It starts as job.LeaseID and changes when the gateway hands the
	// job out again while it still runs here.
	leaseMu sync.Mutex
	lease   string
}

func newHTTPDelivery(job gatewayJob) *httpDelivery {
	return &httpDelivery{job: job, lease: job.LeaseID}
}

func (d *httpDelivery) leaseID() string {
	d.leaseMu.Lock()
	defer d.leaseMu.Unlock()

	return d.lease
}

func (d *httpDelivery) setLeaseID(leaseID string) {
	d.leaseMu.Lock()
	d.lease = leaseID
	d.leaseMu.Unlock()
}

func newHTTPTransport(w *Worker) *httpTransport {
	t := &httpTransport{
		w:                w,
		client:           newGatewayClient(w.opts.http, w.opts.workerID, w.opts.instanceID),
		logger:           w.opts.logger,
		slots:            make(chan struct{}, w.opts.maxParallelJobs),
		held:             map[int64]*httpDelivery{},
		typeRunning:      map[string]int{},
		errorDelay:       5 * time.Second,
		minPollTime:      time.Second,
		renewStep:        250 * time.Millisecond,
		cancellationWait: httpCancellationWait,
	}

	t.leaseSeconds.Store(httpDefaultLeaseSecs)

	return t
}

func (t *httpTransport) start(ctx, startCtx context.Context) error {
	for {
		err := t.w.register(startCtx)

		if err == nil {
			break
		}

		t.logger.Warn("could not register with the worker gateway", "error", err)

		if sleepContext(startCtx, httpRegisterRetryWait) != nil {
			if ctx.Err() != nil {
				return ctx.Err()
			}

			return fmt.Errorf("milvaion: could not register with the worker gateway within %s: %w", t.w.opts.startupTimeout, err)
		}
	}

	t.w.sendHeartbeat(false)
	t.logger.Info("registered", "worker", t.w.opts.workerID, "transport", "http")

	leaseCtx, leaseCancel := context.WithCancel(context.Background())
	// Outlives leasing: jobs that finish during shutdown still need their leases and cancellations.
	bgCtx, bgCancel := context.WithCancel(context.Background())

	t.leaseCancel, t.bgCancel = leaseCancel, bgCancel
	t.leaseDone = make(chan struct{})
	t.bgDone.Add(2)

	go t.leaseLoop(leaseCtx)
	go t.renewLoop(bgCtx)
	go t.cancellationLoop(bgCtx)

	t.logger.Info("leasing jobs over HTTP", "maxParallelJobs", t.w.opts.maxParallelJobs)

	return nil
}

// publish maps the processor's RabbitMQ-named destinations to the gateway endpoints.
func (t *httpTransport) publish(ctx context.Context, exchange, routingKey string, body []byte, o publishOptions) error {
	if exchange == exchangeDeadLetter {
		t.deadLetterFromMessage(body, o)
		return nil
	}

	if exchange != "" {
		return fmt.Errorf("milvaion: no gateway endpoint for exchange %q", exchange)
	}

	err := t.client.publish(ctx, routingKey, body)

	if routingKey == queueWorkerHeartbeat {
		t.afterHeartbeat(err)
	}

	return err
}

// afterHeartbeat registers again once heartbeats get through after failing: the API may have
// dropped the instance meanwhile.
func (t *httpTransport) afterHeartbeat(err error) {
	if err != nil {
		t.heartbeatFailed.Store(true)
		return
	}

	if t.heartbeatFailed.Swap(false) {
		go func() {
			ctx, cancel := context.WithTimeout(context.Background(), 30*time.Second)
			defer cancel()

			if err := t.w.register(ctx); err != nil {
				t.logger.Warn("could not register again with the worker gateway", "error", err)
				t.heartbeatFailed.Store(true)
			}
		}()
	}
}

func (t *httpTransport) leaseLoop(ctx context.Context) {
	defer close(t.leaseDone)

	for ctx.Err() == nil {
		t.leaseOnce(ctx)
	}
}

func (t *httpTransport) leaseOnce(ctx context.Context) {
	select {
	case t.slots <- struct{}{}:
	case <-ctx.Done():
		return
	}

	taken := 1

	for taken < httpMaxJobsPerLease {
		select {
		case t.slots <- struct{}{}:
			taken++
			continue
		default:
		}

		break
	}

	defer func() {
		for ; taken > 0; taken-- {
			<-t.slots
		}
	}()

	started := time.Now()
	response, err := t.client.lease(ctx, taken, t.fullJobTypes())

	if err != nil {
		if ctx.Err() != nil {
			return
		}

		t.logger.Warn("could not lease jobs; trying again", "delay", t.errorDelay, "error", err)
		_ = sleepContext(ctx, t.errorDelay)

		return
	}

	if response.LeaseSeconds > 0 {
		t.leaseSeconds.Store(int64(response.LeaseSeconds))
	}

	for _, job := range response.Jobs {
		if t.takeOverLease(job) {
			// Its slot stays free: the running attempt has one already.
			continue
		}

		if taken == 0 {
			// More jobs than asked for; the slot accounting must hold, so give the rest back.
			t.settle(newHTTPDelivery(job), gatewaySettleRequest{Settlement: settleRequeue})
			continue
		}

		taken--
		t.startJob(job)
	}

	// The API answers at once while it shuts down.
	if len(response.Jobs) == 0 && time.Since(started) < t.minPollTime {
		_ = sleepContext(ctx, t.minPollTime)
	}
}

// fullJobTypes are the job types at their own limit on this instance; the gateway leaves them out.
func (t *httpTransport) fullJobTypes() []string {
	t.mu.Lock()
	defer t.mu.Unlock()

	full := []string{}

	for _, job := range t.w.order {
		if t.typeRunning[strings.ToLower(job.name)] >= job.maxParallelJobs {
			full = append(full, job.name)
		}
	}

	return full
}

// takeOverLease handles a job the gateway hands out again while it still runs here: its lease expired
// meanwhile, for example while the API or its database was away. The running attempt takes over the
// new lease, renews it and settles with it, instead of a second run starting beside it. It returns
// false when the job does not run here.
func (t *httpTransport) takeOverLease(job gatewayJob) bool {
	t.mu.Lock()
	d := t.held[job.ID]
	t.mu.Unlock()

	if d == nil || d.settled.Load() {
		return false
	}

	d.setLeaseID(job.LeaseID)
	t.logger.Warn("job was delivered again while it still runs here; the running attempt takes over the new lease",
		"message", job.ID, "occurrence", job.OccurrenceID)

	return true
}

// startJob runs a leased job. Its instance slot is already taken and is released when it ends.
func (t *httpTransport) startJob(job gatewayJob) {
	d := newHTTPDelivery(job)

	t.mu.Lock()
	t.held[job.ID] = d
	t.mu.Unlock()

	go t.run(d)
}

func (t *httpTransport) run(d *httpDelivery) {
	typeKey := ""

	defer func() {
		t.mu.Lock()

		if t.held[d.job.ID] == d {
			delete(t.held, d.job.ID)
		}

		if typeKey != "" {
			t.typeRunning[typeKey]--
		}

		t.mu.Unlock()
		<-t.slots
	}()

	var head struct {
		JobNameInWorker string `json:"jobNameInWorker"`
	}

	_ = json.Unmarshal([]byte(d.job.Body), &head)

	key := strings.ToLower(strings.TrimSpace(head.JobNameInWorker))
	registered := t.w.jobs[key]
	consumer := &resolvedJob{queue: "http"}

	if registered != nil {
		consumer = registered

		t.mu.Lock()
		full := t.typeRunning[key] >= registered.maxParallelJobs

		if !full {
			t.typeRunning[key]++
			typeKey = key
		}

		t.mu.Unlock()

		if full {
			// More jobs of one type arrived in one answer than may run. The next request leaves the type out.
			t.settle(d, gatewaySettleRequest{Settlement: settleRequeue})
			return
		}
	}

	t.w.proc.handle(delivery{
		body:          []byte(d.job.Body),
		headers:       map[string]any{headerOccurrenceID: d.job.OccurrenceID, headerRetryCount: d.job.RetryCount},
		correlationID: d.job.OccurrenceID,
		redelivered:   d.job.Redelivered,
		ack: func() error {
			t.settle(d, gatewaySettleRequest{Settlement: settleAck})
			return nil
		},
		nack: func(requeue bool) error {
			if requeue {
				t.settle(d, gatewaySettleRequest{Settlement: settleRequeue})
			} else {
				t.settle(d, gatewaySettleRequest{Settlement: settleDeadLetter, RetryCount: d.job.RetryCount, Exception: "The worker rejected the message.", Status: StatusFailed})
			}

			return nil
		},
		reject: func(reason string) error {
			t.settle(d, gatewaySettleRequest{Settlement: settleDeadLetter, RetryCount: d.job.RetryCount, Exception: reason, Status: StatusFailed})
			return nil
		},
		// The API waits out the delay, so the job holds no slot of this instance meanwhile.
		scheduleRetry: func(_ context.Context, r retryRequest) error {
			delay := max(0, int(math.Round(time.Until(r.notBefore).Seconds())))
			t.settle(d, gatewaySettleRequest{Settlement: settleRetry, RetryCount: r.retryCount, MaxRetries: r.maxRetries, DelaySeconds: delay})

			return nil
		},
	}, consumer)
}

// deadLetterFromMessage turns the processor's dead letter message into a dead letter settlement of
// the job's lease. The API keeps the job data it has, so only the failure is sent.
func (t *httpTransport) deadLetterFromMessage(body []byte, o publishOptions) {
	occurrenceID := o.correlationID
	var d *httpDelivery

	t.mu.Lock()

	for _, candidate := range t.held {
		if !candidate.settled.Load() && strings.EqualFold(candidate.job.OccurrenceID, occurrenceID) {
			d = candidate
			break
		}
	}

	t.mu.Unlock()

	if d == nil {
		t.logger.Warn("job could not be dead-lettered: it is not leased any more", "occurrence", occurrenceID)
		return
	}

	var message dlqMessage

	_ = json.Unmarshal(body, &message)

	status := message.Status

	if status == 0 {
		status = StatusFailed
	}

	t.settle(d, gatewaySettleRequest{
		Settlement: settleDeadLetter,
		RetryCount: headerInt(o.headers[headerRetryCount]),
		MaxRetries: headerInt(o.headers[headerMaxRetries]),
		Exception:  message.Exception,
		Status:     status,
	})
}

func headerInt(value any) int {
	return parseRetryCount(map[string]any{headerRetryCount: value})
}

// settle tells the gateway the outcome of a job once. A failure is logged: the lease then expires
// and the API delivers the job again.
func (t *httpTransport) settle(d *httpDelivery, request gatewaySettleRequest) {
	// Also on failure: nothing renews the lease any more.
	if !d.settled.CompareAndSwap(false, true) {
		return
	}

	request.ID = d.job.ID
	request.LeaseID = d.leaseID()

	if request.Settlement == settleDeadLetter && request.Status == 0 {
		request.Status = StatusFailed
	}

	// Not cancelled by shutdown: the outcome has to reach the API.
	ctx, cancel := context.WithTimeout(context.Background(), httpSettleTimeout)
	defer cancel()

	held, err := t.client.settle(ctx, request)

	switch {
	case err != nil:
		t.logger.Error("could not settle a job; the API delivers it again when its lease expires", "message", d.job.ID, "settlement", request.Settlement, "error", err)
	case !held:
		t.logger.Warn("job was settled after its lease had been lost; the API delivers it again", "message", d.job.ID, "occurrence", d.job.OccurrenceID)
	}
}

// renewLoop renews the leases of running jobs every third of the lease time.
func (t *httpTransport) renewLoop(ctx context.Context) {
	defer t.bgDone.Done()

	ticker := time.NewTicker(t.renewStep)
	defer ticker.Stop()

	lastRenewal := time.Now()

	for {
		select {
		case <-ticker.C:
		case <-ctx.Done():
			return
		}

		held := t.unsettled()

		if len(held) == 0 {
			lastRenewal = time.Now()
			continue
		}

		every := time.Duration(t.leaseSeconds.Load()) * time.Second / 3

		if time.Since(lastRenewal) < every {
			continue
		}

		lastRenewal = time.Now()

		for start := 0; start < len(held); start += httpMaxRenewChunk {
			chunk := held[start:min(start+httpMaxRenewChunk, len(held))]
			leases := make([]gatewayLease, len(chunk))
			sent := make(map[int64]gatewayLease, len(chunk))

			for i, d := range chunk {
				leases[i] = gatewayLease{ID: d.job.ID, LeaseID: d.leaseID()}
				sent[d.job.ID] = leases[i]
			}

			response, err := t.client.renew(ctx, leases)

			if err != nil {
				if ctx.Err() != nil {
					return
				}

				if isGatewayStatus(err, http.StatusConflict) {
					t.logger.Warn("the leases of running jobs are not held any more; the API delivers them again")
				} else {
					t.logger.Warn("could not renew the leases of running jobs", "error", err)
				}

				break
			}

			for _, id := range response.Lost {
				if lease, ok := sent[id]; ok {
					t.leaseLost(lease)
				}
			}

			if len(response.Lost) == 0 && response.Renewed < len(t.stillHeld(chunk)) {
				t.logger.Warn("lost the lease of a running job; the API delivers it again")
			}
		}
	}
}

// leaseLost stops a job whose lease another instance has taken over: the API refuses whatever this
// instance still reports for it. Nothing renews or settles it any more, and its run is cancelled
// without a final status. A lease taken over by this instance itself since the renewal was sent
// (a redelivery of the running job) is left alone.
func (t *httpTransport) leaseLost(lease gatewayLease) {
	t.mu.Lock()
	d := t.held[lease.ID]
	t.mu.Unlock()

	if d == nil || d.leaseID() != lease.LeaseID || !d.settled.CompareAndSwap(false, true) {
		return
	}

	t.logger.Warn(fmt.Sprintf("Lost the lease of job message %d (occurrence %s) to another instance. Cancelling its run.", d.job.ID, d.job.OccurrenceID),
		"message", d.job.ID, "occurrence", d.job.OccurrenceID)

	t.w.cancels.abort(d.job.OccurrenceID, ErrLeaseLost)
}

func (t *httpTransport) unsettled() []*httpDelivery {
	t.mu.Lock()
	defer t.mu.Unlock()

	list := make([]*httpDelivery, 0, len(t.held))

	for _, d := range t.held {
		if !d.settled.Load() {
			list = append(list, d)
		}
	}

	return list
}

func (t *httpTransport) stillHeld(chunk []*httpDelivery) []*httpDelivery {
	t.mu.Lock()
	defer t.mu.Unlock()

	var list []*httpDelivery

	for _, d := range chunk {
		if !d.settled.Load() && t.held[d.job.ID] == d {
			list = append(list, d)
		}
	}

	return list
}

// cancellationLoop asks the gateway for cancelled jobs with long polls and stops those that run here.
func (t *httpTransport) cancellationLoop(ctx context.Context) {
	defer t.bgDone.Done()

	for ctx.Err() == nil {
		started := time.Now()
		running := t.w.cancels.ids(httpMaxCancelIDs)
		cancelled, err := t.client.cancellations(ctx, running, t.cancellationWait)

		if err != nil {
			if ctx.Err() != nil {
				return
			}

			t.logger.Warn("could not ask for cancellations; trying again", "delay", t.errorDelay, "error", err)
			_ = sleepContext(ctx, t.errorDelay)

			continue
		}

		stopped := 0

		for _, occurrenceID := range cancelled {
			if t.w.cancels.cancel(occurrenceID, "") {
				stopped++
				t.logger.Info("cancelling occurrence", "occurrence", occurrenceID)
			}
		}

		if stopped == 0 && time.Since(started) < t.minPollTime {
			_ = sleepContext(ctx, t.minPollTime)
		}
	}
}

// stopConsuming stops leasing; running jobs keep their leases.
func (t *httpTransport) stopConsuming() {
	if t.leaseCancel == nil {
		return
	}

	t.leaseCancel()
	<-t.leaseDone
}

// drained: interrupted jobs were already settled as requeue. Stops renewing and asking for cancellations.
func (t *httpTransport) drained() {
	if t.bgCancel == nil {
		return
	}

	t.bgCancel()
	t.bgDone.Wait()
}

func (t *httpTransport) close() { t.client.close() }
