package client

import (
	"context"
	"encoding/json"
	"fmt"
	"net/http"
	"net/url"
)

// Enum names of the workflow API, in its numeric order.
var (
	WorkflowFailureStrategies = []string{"StopOnFirstFailure", "ContinueOnFailure"}
	WorkflowOverlapPolicies   = []string{"Allow", "Skip", "Queue", "GroupRoundRobin", "CancelInProgress", "CancelNewest"}
	// WorkflowNodeTypes are the node type names in the order they are listed. Their API values are not their
	// indexes: the later types have fixed values (see WorkflowNodeTypeValues).
	WorkflowNodeTypes = []string{"Task", "Condition", "Merge", "Switch", "Delay", "WaitForEvent", "Approval", "ForEach", "SubWorkflow", "Agent", "Transform", "KvStore", "FileData", "Knowledge", "TryCatch"}
	WorkflowBackoffs  = []string{"Fixed", "Exponential"}
	WorkflowRetryOn   = []string{"Any", "Transient"}
)

// WorkflowNodeTypeValues maps each node type name to its value in the API's WorkflowNodeType enum.
var WorkflowNodeTypeValues = map[string]int{
	"Task": 0, "Condition": 1, "Merge": 2, "Switch": 3, "Delay": 4, "WaitForEvent": 5, "Approval": 6,
	"ForEach": 7, "SubWorkflow": 8, "Agent": 9, "Transform": 20, "KvStore": 30, "FileData": 40, "Knowledge": 50,
	"TryCatch": 60,
}

// WorkflowNodeTypeName returns the node type with the API value v, or "".
func WorkflowNodeTypeName(v int) string {
	for name, value := range WorkflowNodeTypeValues {
		if value == v {
			return name
		}
	}
	return ""
}

// WorkflowSummary is one row of the workflow list.
type WorkflowSummary struct {
	ID       string `json:"id"`
	Name     string `json:"name"`
	Tags     string `json:"tags"`
	IsActive bool   `json:"isActive"`
	Version  int    `json:"version"`
	HasDraft bool   `json:"hasDraft"`
}

// WorkflowStep is a step of a workflow detail.
type WorkflowStep struct {
	ID             string          `json:"id"`
	NodeType       json.RawMessage `json:"nodeType"`
	JobID          *string         `json:"jobId"`
	JobDisplayName string          `json:"jobDisplayName"`
	StepName       string          `json:"stepName"`
	Order          int             `json:"order"`
	Key            string          `json:"key"`
	Config         json.RawMessage `json:"config"`
	Input          json.RawMessage `json:"input"`
	Policy         json.RawMessage `json:"policy"`
	DelaySeconds   int             `json:"delaySeconds"`
	Disabled       bool            `json:"disabled"`
	PositionX      *float64        `json:"positionX"`
	PositionY      *float64        `json:"positionY"`
}

// WorkflowEdge is an edge of a workflow detail.
type WorkflowEdge struct {
	SourceStepID   string `json:"sourceStepId"`
	TargetStepID   string `json:"targetStepId"`
	SourcePort     string `json:"sourcePort"`
	TargetPort     string `json:"targetPort"`
	Label          string `json:"label"`
	Order          int    `json:"order"`
	EdgeConfigJSON string `json:"edgeConfigJson"`
}

// Workflow is a workflow as returned by GET /workflows/workflow.
type Workflow struct {
	ID                string          `json:"id"`
	Name              string          `json:"name"`
	Description       string          `json:"description"`
	Tags              string          `json:"tags"`
	IsActive          bool            `json:"isActive"`
	FailureStrategy   json.RawMessage `json:"failureStrategy"`
	MaxStepRetries    int             `json:"maxStepRetries"`
	MaxRetryAfter     int             `json:"maxRetryAfter"`
	TimeoutSeconds    *int            `json:"timeoutSeconds"`
	Version           int             `json:"version"`
	CronExpression    string          `json:"cronExpression"`
	TimeZoneID        string          `json:"timeZoneId"`
	OverlapPolicy     json.RawMessage `json:"overlapPolicy"`
	MaxConcurrentRuns *int            `json:"maxConcurrentRuns"`
	ConcurrencyKey    string          `json:"concurrencyKey"`
	ConcurrencyGroup  string          `json:"concurrencyGroup"`
	DeadlineSeconds   *int            `json:"deadlineSeconds"`
	ExposeAsTool      bool            `json:"exposeAsTool"`
	ScheduleInput     json.RawMessage `json:"scheduleInput"`
	Draft             json.RawMessage `json:"draft"`
	InputSchema       json.RawMessage `json:"inputSchema"`
	Notes             json.RawMessage `json:"notes"`
	Steps             []WorkflowStep  `json:"steps"`
	Edges             []WorkflowEdge  `json:"edges"`
}

// HasDraft reports whether the workflow has unpublished edits.
func (w *Workflow) HasDraft() bool { return !isNull(w.Draft) }

// WorkflowTrigger is a trigger of a workflow. Its token is never returned.
type WorkflowTrigger struct {
	ID   string `json:"id"`
	Name string `json:"name"`
	// Kind is the trigger kind, as a name or the enum's number.
	Kind json.RawMessage `json:"kind"`
	// Config is the trigger's settings; secrets in it are names of project secrets.
	Config                 json.RawMessage `json:"config"`
	IsEnabled              bool            `json:"isEnabled"`
	SecretName             string          `json:"secretName"`
	ResponseTimeoutSeconds *int            `json:"responseTimeoutSeconds"`
	RateLimitPerMinute     int             `json:"rateLimitPerMinute"`
}

// WorkflowTriggerToken is what creating or rotating a trigger returns once.
type WorkflowTriggerToken struct {
	ID    string `json:"id"`
	Token string `json:"token"`
	Path  string `json:"path"`
}

// ListWorkflows returns every workflow, following pagination.
func (c *Client) ListWorkflows(ctx context.Context) ([]WorkflowSummary, error) {
	var all []WorkflowSummary
	for page := 1; ; page++ {
		req := listRequest{PageNumber: page, RowCount: pageSize, Sorting: &sorting{SortBy: "Id", Type: 0}}
		env, err := c.do(ctx, http.MethodPatch, "/workflows", nil, req)
		if err != nil {
			return nil, err
		}
		var rows []WorkflowSummary
		if err := decodeData(env, &rows); err != nil {
			return nil, err
		}
		all = append(all, rows...)
		if len(rows) < pageSize || (env.TotalDataCount != nil && len(all) >= *env.TotalDataCount) {
			return all, nil
		}
	}
}

// GetWorkflow returns a workflow by id, or ErrNotFound.
func (c *Client) GetWorkflow(ctx context.Context, id string) (*Workflow, error) {
	env, err := c.do(ctx, http.MethodGet, "/workflows/workflow", url.Values{"WorkflowId": {id}}, nil)
	if err != nil {
		return nil, err
	}
	if isNull(env.Data) {
		return nil, fmt.Errorf("workflow %s: %w", id, ErrNotFound)
	}
	var w Workflow
	if err := json.Unmarshal(env.Data, &w); err != nil {
		return nil, err
	}
	return &w, nil
}

// CreateWorkflow creates a workflow from a CreateWorkflowCommand body and returns its id.
func (c *Client) CreateWorkflow(ctx context.Context, body map[string]any) (string, error) {
	env, err := c.do(ctx, http.MethodPost, "/workflows/workflow", nil, body)
	if err != nil {
		return "", err
	}
	var id string
	if err := decodeData(env, &id); err != nil {
		return "", err
	}
	return id, nil
}

// UpdateWorkflow applies a partial update. Each entry of changes is a property of UpdateWorkflowCommand; only
// those are changed. The definition is published at once.
func (c *Client) UpdateWorkflow(ctx context.Context, id string, changes map[string]any) error {
	body := map[string]any{"workflowId": id, "publish": true}
	for k, v := range changes {
		body[k] = Updated(v)
	}
	_, err := c.do(ctx, http.MethodPut, "/workflows/workflow", nil, body)
	return err
}

// DeleteWorkflow deletes a workflow.
func (c *Client) DeleteWorkflow(ctx context.Context, id string) error {
	_, err := c.do(ctx, http.MethodDelete, "/workflows/workflow", url.Values{"WorkflowId": {id}}, nil)
	return err
}

// ListWorkflowTriggers returns the webhook triggers of a workflow.
func (c *Client) ListWorkflowTriggers(ctx context.Context, workflowID string) ([]WorkflowTrigger, error) {
	env, err := c.do(ctx, http.MethodGet, "/workflows/workflow/triggers", url.Values{"WorkflowId": {workflowID}}, nil)
	if err != nil {
		return nil, err
	}
	var rows []WorkflowTrigger
	if err := decodeData(env, &rows); err != nil {
		return nil, err
	}
	return rows, nil
}

// CreateWorkflowTrigger adds a webhook trigger. The token in the result is shown only this once.
func (c *Client) CreateWorkflowTrigger(ctx context.Context, body map[string]any) (*WorkflowTriggerToken, error) {
	env, err := c.do(ctx, http.MethodPost, "/workflows/workflow/triggers", nil, body)
	if err != nil {
		return nil, err
	}
	var token WorkflowTriggerToken
	if err := decodeData(env, &token); err != nil {
		return nil, err
	}
	return &token, nil
}

// UpdateWorkflowTrigger applies a partial update to a trigger.
func (c *Client) UpdateWorkflowTrigger(ctx context.Context, id string, changes map[string]any) error {
	body := map[string]any{"triggerId": id}
	for k, v := range changes {
		body[k] = Updated(v)
	}
	_, err := c.do(ctx, http.MethodPut, "/workflows/workflow/triggers", nil, body)
	return err
}

// DeleteWorkflowTrigger removes a trigger.
func (c *Client) DeleteWorkflowTrigger(ctx context.Context, id string) error {
	_, err := c.do(ctx, http.MethodDelete, "/workflows/workflow/triggers", url.Values{"TriggerId": {id}}, nil)
	return err
}

// DiscardWorkflowDraft throws away the unpublished edits of a workflow.
func (c *Client) DiscardWorkflowDraft(ctx context.Context, id string) error {
	_, err := c.do(ctx, http.MethodDelete, "/workflows/workflow/draft", url.Values{"WorkflowId": {id}}, nil)
	return err
}
