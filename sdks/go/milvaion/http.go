package milvaion

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/url"
	"strings"
	"time"
)

// HTTP transport: the worker talks to the API's worker gateway instead of a broker, for an API in
// PostgreSQL-only mode (MilvaionConfig:Transport:Type=Postgres). See docs/portaldocs/37-worker-gateway.md.

const transportHTTP = "http"

// HTTPOptions configures the HTTP transport. BaseURL and APIKey are required.
type HTTPOptions struct {
	// BaseURL is the address of the Milvaion API, with its base path if it has one, for example
	// "https://milvaion.example.com". Env: MILVAION_BASE_URL.
	BaseURL string
	// APIKey is an API key with the WorkerGateway.Connect permission, sent in the X-ApiKey header.
	// Env: MILVAION_API_KEY.
	APIKey string
	// RequestTimeout of one request, on top of the time a long poll waits. Default: 30s.
	// Env: MILVAION_HTTP_REQUEST_TIMEOUT_SECONDS.
	RequestTimeout time.Duration
	// LeaseWait is how long a request for jobs waits for one, at most 30s. Negative does not wait.
	// Default: 20s. Env: MILVAION_HTTP_LEASE_WAIT_SECONDS (0 does not wait).
	LeaseWait time.Duration
}

type resolvedHTTP struct {
	gatewayURL     string // ".../api/v1/worker-gateway/"
	apiKey         string
	requestTimeout time.Duration
	leaseWait      time.Duration
}

const maxGatewayWait = 30 * time.Second

func resolveHTTP(o HTTPOptions) (resolvedHTTP, error) {
	base := strings.TrimSpace(o.BaseURL)
	parsed, err := url.Parse(base)

	if base == "" || err != nil || (parsed.Scheme != "http" && parsed.Scheme != "https") || parsed.Host == "" {
		return resolvedHTTP{}, errors.New("milvaion: HTTP.BaseURL must be the http(s) address of the Milvaion API")
	}

	if strings.TrimSpace(o.APIKey) == "" {
		return resolvedHTTP{}, errors.New("milvaion: HTTP.APIKey is required")
	}

	wait := orDefault(o.LeaseWait, 20*time.Second)

	if wait > maxGatewayWait {
		wait = maxGatewayWait
	}

	return resolvedHTTP{
		gatewayURL:     strings.TrimRight(base, "/") + "/api/v1/worker-gateway/",
		apiKey:         strings.TrimSpace(o.APIKey),
		requestTimeout: max(time.Second, positiveOr(o.RequestTimeout, 30*time.Second)),
		leaseWait:      wait.Truncate(time.Second),
	}, nil
}

func httpEnv(h *HTTPOptions, env func(string) string) {
	if h.BaseURL == "" {
		h.BaseURL = env("MILVAION_BASE_URL")
	}

	if h.APIKey == "" {
		h.APIKey = env("MILVAION_API_KEY")
	}
}

// Gateway settlements.
const (
	settleAck        = 0
	settleRequeue    = 1
	settleRetry      = 2
	settleDeadLetter = 3
)

type gatewayLease struct {
	ID      int64  `json:"id"`
	LeaseID string `json:"leaseId"`
}

type gatewayJob struct {
	ID           int64  `json:"id"`
	LeaseID      string `json:"leaseId"`
	OccurrenceID string `json:"occurrenceId"`
	RetryCount   int    `json:"retryCount"`
	Redelivered  bool   `json:"redelivered"`
	Body         string `json:"body"`
}

type gatewayLeaseRequest struct {
	WorkerID string `json:"workerId"`
	// InstanceID becomes the holder of the leases; the API refuses settlements and statuses of
	// another holder once a lease has been taken over.
	InstanceID       string   `json:"instanceId"`
	MaxJobs          int      `json:"maxJobs"`
	WaitSeconds      int      `json:"waitSeconds"`
	ExcludedJobTypes []string `json:"excludedJobTypes"`
}

type gatewayLeaseResponse struct {
	LeaseSeconds int          `json:"leaseSeconds"`
	Jobs         []gatewayJob `json:"jobs"`
}

type gatewayRenewRequest struct {
	WorkerID string         `json:"workerId"`
	Leases   []gatewayLease `json:"leases"`
}

type gatewayRenewResponse struct {
	Renewed int `json:"renewed"`
	// Lost are the message ids of the request whose lease was not held any more. Older APIs leave it out.
	Lost []int64 `json:"lost"`
}

type gatewaySettleRequest struct {
	WorkerID     string `json:"workerId"`
	ID           int64  `json:"id"`
	LeaseID      string `json:"leaseId"`
	Settlement   int    `json:"settlement"`
	RetryCount   int    `json:"retryCount"`
	MaxRetries   int    `json:"maxRetries"`
	DelaySeconds int    `json:"delaySeconds"`
	Exception    string `json:"exception,omitempty"`
	Status       Status `json:"status"`
}

type gatewayCancellationRequest struct {
	WorkerID      string   `json:"workerId"`
	OccurrenceIDs []string `json:"occurrenceIds"`
	WaitSeconds   int      `json:"waitSeconds"`
}

type gatewayCancellationResponse struct {
	OccurrenceIDs []string `json:"occurrenceIds"`
}

// gatewayError is an answer of the gateway that is not a success.
type gatewayError struct {
	status  int
	path    string
	message string
}

func (e *gatewayError) Error() string {
	if e.message == "" {
		return fmt.Sprintf("milvaion: the worker gateway answered %d to %s", e.status, e.path)
	}

	return fmt.Sprintf("milvaion: the worker gateway answered %d to %s: %s", e.status, e.path, e.message)
}

func isGatewayStatus(err error, status int) bool {
	var g *gatewayError

	return errors.As(err, &g) && g.status == status
}

// gatewayClient talks to the API's /worker-gateway. The API key goes in a header only, never in a
// URL or a log message.
type gatewayClient struct {
	cfg        resolvedHTTP
	workerID   string
	instanceID string
	client     *http.Client
	attempts   int
	retryDelay time.Duration // delay before attempt n+1 is n * retryDelay
}

func newGatewayClient(cfg resolvedHTTP, workerID, instanceID string) *gatewayClient {
	transport := http.DefaultTransport.(*http.Transport).Clone()
	transport.IdleConnTimeout = 90 * time.Second

	return &gatewayClient{
		cfg:        cfg,
		workerID:   workerID,
		instanceID: instanceID,
		client: &http.Client{
			Transport: transport,
			// Redirects are refused: they would send the API key to another address.
			CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse },
		},
		attempts:   3,
		retryDelay: time.Second,
	}
}

func (c *gatewayClient) leaseWaitSeconds() int { return int(c.cfg.leaseWait / time.Second) }

// ping checks that the gateway answers and accepts the key.
func (c *gatewayClient) ping(ctx context.Context) error {
	_, err := c.send(ctx, http.MethodGet, "ping", nil, 0)
	return err
}

// publish sends a worker message that a broker would carry in queue.
func (c *gatewayClient) publish(ctx context.Context, queue string, body []byte) error {
	path := ""
	attempts := c.attempts

	switch queue {
	case queueWorkerRegistration:
		path = "register"
	case queueWorkerHeartbeat:
		path = "heartbeat"
		// A late heartbeat is worthless; the next one replaces it.
		attempts = 1
	case queueStatusUpdates:
		path = "status"
	case queueWorkerLogs:
		path = "logs?workerId=" + url.QueryEscape(c.workerID)
	default:
		return fmt.Errorf("milvaion: queue %q is not available over HTTP", queue)
	}

	return c.postWithRetry(ctx, path, body, attempts)
}

func (c *gatewayClient) lease(ctx context.Context, maxJobs int, excluded []string) (gatewayLeaseResponse, error) {
	if excluded == nil {
		excluded = []string{}
	}

	var response gatewayLeaseResponse
	wait := c.leaseWaitSeconds()
	err := c.post(ctx, "lease", gatewayLeaseRequest{WorkerID: c.workerID, InstanceID: c.instanceID, MaxJobs: maxJobs, WaitSeconds: wait, ExcludedJobTypes: excluded},
		time.Duration(wait)*time.Second, &response)

	return response, err
}

// renew returns how many of the leases were still held, and the message ids of those that were not.
func (c *gatewayClient) renew(ctx context.Context, leases []gatewayLease) (gatewayRenewResponse, error) {
	var response gatewayRenewResponse
	err := c.post(ctx, "renew", gatewayRenewRequest{WorkerID: c.workerID, Leases: leases}, 0, &response)

	return response, err
}

// settle returns false when the lease was not held any more (409).
func (c *gatewayClient) settle(ctx context.Context, request gatewaySettleRequest) (bool, error) {
	request.WorkerID = c.workerID
	body, err := json.Marshal(request)

	if err != nil {
		return false, err
	}

	if err := c.postWithRetry(ctx, "settle", body, c.attempts); err != nil {
		if isGatewayStatus(err, http.StatusConflict) {
			return false, nil
		}

		return false, err
	}

	return true, nil
}

func (c *gatewayClient) cancellations(ctx context.Context, occurrenceIDs []string, waitSeconds int) ([]string, error) {
	if occurrenceIDs == nil {
		occurrenceIDs = []string{}
	}

	var response gatewayCancellationResponse
	err := c.post(ctx, "cancellations", gatewayCancellationRequest{WorkerID: c.workerID, OccurrenceIDs: occurrenceIDs, WaitSeconds: waitSeconds},
		time.Duration(waitSeconds)*time.Second, &response)

	return response.OccurrenceIDs, err
}

func (c *gatewayClient) post(ctx context.Context, path string, request any, wait time.Duration, response any) error {
	body, err := json.Marshal(request)

	if err != nil {
		return err
	}

	content, err := c.send(ctx, http.MethodPost, path, body, wait)

	if err != nil {
		return err
	}

	if err := json.Unmarshal(content, response); err != nil {
		return fmt.Errorf("milvaion: the worker gateway answered %s with invalid JSON: %w", path, err)
	}

	return nil
}

func (c *gatewayClient) postWithRetry(ctx context.Context, path string, body []byte, attempts int) error {
	for attempt := 1; ; attempt++ {
		_, err := c.send(ctx, http.MethodPost, path, body, 0)

		if err == nil || attempt >= attempts || !isTransient(err) || ctx.Err() != nil {
			return err
		}

		if sleepContext(ctx, time.Duration(attempt)*c.retryDelay) != nil {
			return err
		}
	}
}

func (c *gatewayClient) send(ctx context.Context, method, path string, body []byte, wait time.Duration) ([]byte, error) {
	reqCtx, cancel := context.WithTimeout(ctx, wait+c.cfg.requestTimeout)
	defer cancel()

	var reader io.Reader

	if body != nil {
		reader = bytes.NewReader(body)
	}

	request, err := http.NewRequestWithContext(reqCtx, method, c.cfg.gatewayURL+path, reader)

	if err != nil {
		return nil, err
	}

	request.Header.Set("X-ApiKey", c.cfg.apiKey)
	request.Header.Set("Accept", "application/json")

	if body != nil {
		request.Header.Set("Content-Type", "application/json; charset=utf-8")
	}

	response, err := c.client.Do(request)

	if err != nil {
		if ctx.Err() == nil && reqCtx.Err() != nil {
			return nil, fmt.Errorf("milvaion: the worker gateway did not answer %s in time: %w", stripQuery(path), errGatewayTimeout)
		}

		// url.Error carries the URL, which holds no secret: the key is in a header.
		return nil, err
	}

	defer response.Body.Close()

	content, err := io.ReadAll(io.LimitReader(response.Body, 64<<20))

	if err != nil {
		return nil, err
	}

	if response.StatusCode < 200 || response.StatusCode > 299 {
		return nil, &gatewayError{status: response.StatusCode, path: stripQuery(path), message: readMessage(content)}
	}

	return content, nil
}

var errGatewayTimeout = errors.New("timeout")

func isTransient(err error) bool {
	var g *gatewayError

	if errors.As(err, &g) {
		return g.status >= 500 || g.status == http.StatusTooManyRequests
	}

	var netErr net.Error

	return errors.Is(err, errGatewayTimeout) || errors.As(err, &netErr) || errors.Is(err, io.ErrUnexpectedEOF) || errors.Is(err, io.EOF)
}

func readMessage(content []byte) string {
	var body struct {
		Message string `json:"message"`
	}

	if json.Unmarshal(content, &body) == nil {
		return body.Message
	}

	return ""
}

func stripQuery(path string) string {
	if i := strings.IndexByte(path, '?'); i >= 0 {
		return path[:i]
	}

	return path
}

func (c *gatewayClient) close() { c.client.CloseIdleConnections() }
