package client

import (
	"context"
	"encoding/json"
	"net/http"
)

// ImportFile is one file of an import, as text.
type ImportFile struct {
	Name    string `json:"name"`
	Content string `json:"content"`
}

// ImportOptions shape a plan: the workers jobs go to, the default time zone and the crontab format.
type ImportOptions struct {
	HTTPWorkerID    string `json:"httpWorkerId,omitempty"`
	CommandWorkerID string `json:"commandWorkerId,omitempty"`
	SQLWorkerID     string `json:"sqlWorkerId,omitempty"`
	TargetWorkerID  string `json:"targetWorkerId,omitempty"`
	TimeZoneID      string `json:"timeZoneId,omitempty"`
	CrontabFormat   string `json:"crontabFormat,omitempty"`
}

// ImportRequest is the body of plan, apply and files.
type ImportRequest struct {
	Source  string        `json:"source"`
	Files   []ImportFile  `json:"files"`
	Options ImportOptions `json:"options"`
	Keys    []string      `json:"keys,omitempty"`
}

// ImportNote says what to know or finish about an item.
type ImportNote struct {
	Level   string `json:"level"`
	Message string `json:"message"`
}

// ImportPlanItem is one job or workflow of a plan.
type ImportPlanItem struct {
	Key        string          `json:"key"`
	Kind       string          `json:"kind"`
	OriginalID string          `json:"originalId"`
	Name       string          `json:"name"`
	Status     string          `json:"status"`
	Action     string          `json:"action"`
	Summary    string          `json:"summary"`
	Notes      []ImportNote    `json:"notes"`
	DependsOn  []string        `json:"dependsOn"`
	Job        json.RawMessage `json:"job,omitempty"`
	Workflow   json.RawMessage `json:"workflow,omitempty"`
}

// ImportSecret is a secret the imported items refer to.
type ImportSecret struct {
	Name    string   `json:"name"`
	FoundIn string   `json:"foundIn"`
	Items   []string `json:"items"`
	Exists  bool     `json:"exists"`
}

// ImportSummary counts the items of a plan or report.
type ImportSummary struct {
	Converted      int `json:"converted"`
	NeedsAttention int `json:"needsAttention"`
	Unsupported    int `json:"unsupported"`
	Updates        int `json:"updates"`
	Unchanged      int `json:"unchanged"`
}

// ImportGeneratedFile is a file the plan generates.
type ImportGeneratedFile struct {
	Path        string `json:"path"`
	Description string `json:"description"`
}

// ImportPlan is the dry run of an import.
type ImportPlan struct {
	Source  string                `json:"source"`
	Items   []ImportPlanItem      `json:"items"`
	Secrets []ImportSecret        `json:"secrets"`
	Notes   []ImportNote          `json:"notes"`
	Files   []ImportGeneratedFile `json:"files"`
	Workers map[string]*string    `json:"workers"`
	Summary ImportSummary         `json:"summary"`
}

// ImportReportItem is one applied item.
type ImportReportItem struct {
	Key      string       `json:"key"`
	Name     string       `json:"name"`
	Kind     string       `json:"kind"`
	Status   string       `json:"status"`
	Result   string       `json:"result"`
	EntityID *string      `json:"entityId"`
	IsActive bool         `json:"isActive"`
	Notes    []ImportNote `json:"notes"`
}

// ImportTriggerToken is the address of a webhook trigger apply created. It holds the token and is shown once.
type ImportTriggerToken struct {
	Workflow string `json:"workflow"`
	Trigger  string `json:"trigger"`
	Path     string `json:"path"`
}

// ImportReport is what apply did.
type ImportReport struct {
	Source        string               `json:"source"`
	Items         []ImportReportItem   `json:"items"`
	Secrets       []ImportSecret       `json:"secrets"`
	TriggerTokens []ImportTriggerToken `json:"triggerTokens"`
	Summary       ImportSummary        `json:"summary"`
}

// ImportFiles is the zip of generated files, base64.
type ImportFiles struct {
	FileName string   `json:"fileName"`
	Content  string   `json:"content"`
	Files    []string `json:"files"`
}

// PlanImport returns the plan of an import. It changes nothing.
func (c *Client) PlanImport(ctx context.Context, req ImportRequest) (*ImportPlan, error) {
	env, err := c.do(ctx, http.MethodPost, "/imports/plan", nil, req)
	if err != nil {
		return nil, err
	}
	var plan ImportPlan
	return &plan, decodeData(env, &plan)
}

// ApplyImport creates the selected items of an import in the key's project.
func (c *Client) ApplyImport(ctx context.Context, req ImportRequest) (*ImportReport, error) {
	env, err := c.do(ctx, http.MethodPost, "/imports/apply", nil, req)
	if err != nil {
		return nil, err
	}
	var report ImportReport
	return &report, decodeData(env, &report)
}

// ImportFilesZip returns the files an import generates: job stubs and worker configuration.
func (c *Client) ImportFilesZip(ctx context.Context, req ImportRequest) (*ImportFiles, error) {
	env, err := c.do(ctx, http.MethodPost, "/imports/files", nil, req)
	if err != nil {
		return nil, err
	}
	var files ImportFiles
	return &files, decodeData(env, &files)
}
