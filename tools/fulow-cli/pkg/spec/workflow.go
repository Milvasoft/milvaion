package spec

import (
	"bytes"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"reflect"
	"regexp"
	"sort"
	"strconv"
	"strings"

	"gopkg.in/yaml.v3"

	"github.com/Milvasoft/fulow/tools/fulow-cli/pkg/client"
)

// KindWorkflow is a workflow document.
const KindWorkflow = "Workflow"

// AppliedTagPrefix starts the tag apply writes on a workflow it changed. The rest of the tag is a fingerprint of
// what apply left on the server, so the next apply can tell whether somebody changed the workflow in between.
const AppliedTagPrefix = "fulow-applied:"

// Workflow is one workflow in the desired state, or one read from the server.
type Workflow struct {
	// Name is the workflow's name. It is the key apply matches on, so the same file works on every server.
	Name string
	Spec WorkflowSpec
	// Source says where the workflow was defined, for error messages.
	Source string
}

// WorkflowSpec is the spec of a Workflow document. Steps reference jobs by display name and each other by key;
// nothing in it is a server id.
type WorkflowSpec struct {
	Description     string   `yaml:"description,omitempty" json:"description,omitempty"`
	Tags            []string `yaml:"tags,omitempty" json:"tags,omitempty"`
	Active          *bool    `yaml:"active,omitempty" json:"active,omitempty"`
	FailureStrategy string   `yaml:"failureStrategy,omitempty" json:"failureStrategy,omitempty"`
	MaxStepRetries  *int     `yaml:"maxStepRetries,omitempty" json:"maxStepRetries,omitempty"`
	MaxRetryAfter   *int     `yaml:"maxRetryAfter,omitempty" json:"maxRetryAfter,omitempty"`
	TimeoutSeconds  *int     `yaml:"timeoutSeconds,omitempty" json:"timeoutSeconds,omitempty"`
	// ExposeAsTool offers the workflow as a tool to AI agents and MCP clients. Default false.
	ExposeAsTool *bool             `yaml:"exposeAsTool,omitempty" json:"exposeAsTool,omitempty"`
	Schedule     *WorkflowSchedule `yaml:"schedule,omitempty" json:"schedule,omitempty"`
	InputSchema  any               `yaml:"inputSchema,omitempty" json:"inputSchema,omitempty"`
	// Notes are the notes on the designer's canvas. Leaving them out keeps the server's.
	Notes    any                    `yaml:"notes,omitempty" json:"notes,omitempty"`
	Steps    []WorkflowStepSpec     `yaml:"steps" json:"steps"`
	Edges    []WorkflowEdgeSpec     `yaml:"edges,omitempty" json:"edges,omitempty"`
	Triggers *[]WorkflowTriggerSpec `yaml:"triggers,omitempty" json:"triggers,omitempty"`
}

// WorkflowSchedule starts runs on a cron schedule. Its concurrency settings (overlapPolicy, maxConcurrentRuns,
// concurrencyKey, concurrencyGroup) apply to every run of the workflow, however it starts.
type WorkflowSchedule struct {
	Cron              string `yaml:"cron,omitempty" json:"cron,omitempty"`
	TimeZone          string `yaml:"timeZone,omitempty" json:"timeZone,omitempty"`
	OverlapPolicy     string `yaml:"overlapPolicy,omitempty" json:"overlapPolicy,omitempty"`
	MaxConcurrentRuns *int   `yaml:"maxConcurrentRuns,omitempty" json:"maxConcurrentRuns,omitempty"`
	// ConcurrencyKey is an expression ({{ input.customerId }}); runs with the same key share maxConcurrentRuns and
	// overlapPolicy.
	ConcurrencyKey string `yaml:"concurrencyKey,omitempty" json:"concurrencyKey,omitempty"`
	// ConcurrencyGroup is the name of a limit shared with other workflows and jobs.
	ConcurrencyGroup string `yaml:"concurrencyGroup,omitempty" json:"concurrencyGroup,omitempty"`
	DeadlineSeconds  *int   `yaml:"deadlineSeconds,omitempty" json:"deadlineSeconds,omitempty"`
	Input            any    `yaml:"input,omitempty" json:"input,omitempty"`
}

// WorkflowStepSpec is one node of the graph.
type WorkflowStepSpec struct {
	// Key identifies the step inside the workflow. Edges, expressions and apply use it.
	Key  string `yaml:"key" json:"key"`
	Name string `yaml:"name,omitempty" json:"name,omitempty"`
	Type string `yaml:"type,omitempty" json:"type,omitempty"`
	// Job is the display name of the job a Task step runs.
	Job          string `yaml:"job,omitempty" json:"job,omitempty"`
	Config       any    `yaml:"config,omitempty" json:"config,omitempty"`
	Input        any    `yaml:"input,omitempty" json:"input,omitempty"`
	Policy       any    `yaml:"policy,omitempty" json:"policy,omitempty"`
	DelaySeconds int    `yaml:"delaySeconds,omitempty" json:"delaySeconds,omitempty"`
	// Disabled turns the step off: a run skips it and takes its success path. Not for Condition, Switch or Merge.
	Disabled bool `yaml:"disabled,omitempty" json:"disabled,omitempty"`
	// Body holds the steps a TryCatch tries, or that a ForEach runs for every item instead of another workflow.
	Body     *WorkflowBodySpec `yaml:"body,omitempty" json:"body,omitempty"`
	Position *Position         `yaml:"position,omitempty" json:"position,omitempty"`
}

// WorkflowBodySpec is the steps inside a ForEach or TryCatch step, and the edges between them. Their keys share
// the workflow's key space; their edges connect steps of the same body only.
type WorkflowBodySpec struct {
	Steps []WorkflowStepSpec `yaml:"steps" json:"steps"`
	Edges []WorkflowEdgeSpec `yaml:"edges,omitempty" json:"edges,omitempty"`
}

// Position is where the designer draws a step. Leaving it out keeps the server's.
type Position struct {
	X float64 `yaml:"x" json:"x"`
	Y float64 `yaml:"y" json:"y"`
}

// WorkflowEdgeSpec connects two steps by key.
type WorkflowEdgeSpec struct {
	From     string `yaml:"from" json:"from"`
	To       string `yaml:"to" json:"to"`
	FromPort string `yaml:"fromPort,omitempty" json:"fromPort,omitempty"`
	ToPort   string `yaml:"toPort,omitempty" json:"toPort,omitempty"`
	Label    string `yaml:"label,omitempty" json:"label,omitempty"`
	Order    int    `yaml:"order,omitempty" json:"order,omitempty"`
	Config   any    `yaml:"config,omitempty" json:"config,omitempty"`
}

// WorkflowTriggerSpec is a trigger of a workflow: a webhook, or any other kind with its config. A token is never
// written: the server shows it once, when the trigger is created, and every environment has its own.
type WorkflowTriggerSpec struct {
	Name string `yaml:"name" json:"name"`
	// Kind is one of TriggerKinds; omitted means Webhook. It cannot change: apply replaces a trigger whose kind does.
	Kind    string `yaml:"kind,omitempty" json:"kind,omitempty"`
	Enabled *bool  `yaml:"enabled,omitempty" json:"enabled,omitempty"`
	// Config holds the settings of the kind as the API takes them, except that every field naming a project
	// secret is written secret://name.
	Config any `yaml:"config,omitempty" json:"config,omitempty"`
	// Secret is the name of a project secret, not its value.
	Secret                 string `yaml:"secret,omitempty" json:"secret,omitempty"`
	ResponseTimeoutSeconds *int   `yaml:"responseTimeoutSeconds,omitempty" json:"responseTimeoutSeconds,omitempty"`
	RateLimitPerMinute     *int   `yaml:"rateLimitPerMinute,omitempty" json:"rateLimitPerMinute,omitempty"`
}

// Defaults of the workflow API, used to fill and to omit values.
const (
	defaultFailureStrategy = "StopOnFirstFailure"
	defaultMaxRetryAfter   = 10
	defaultTimeZone        = "UTC"
	defaultOverlapPolicy   = "Allow"
	defaultNodeType        = "Task"
	defaultRateLimit       = 60
	// maxBodySteps is the most steps a body holds.
	maxBodySteps = 100
)

// bodyConfigKey is the config property a ForEach or TryCatch step keeps its body in, in the API.
const bodyConfigKey = "body"

// inlineConfigKey is the config property of a Task step that runs a job type on a worker without a job.
const inlineConfigKey = "inline"

// NodeTypeDocs describes each node type, for `fulow schema`.
var NodeTypeDocs = map[string]string{
	"Task":         "Runs a job (job: its name), or an inline job type (config.inline: {workerId, jobType}). Ports success, error.",
	"Condition":    "config.expression; ports true, false.",
	"Merge":        "Joins branches; config.mode all | any | count. Port out.",
	"Switch":       "config.cases [{port, expression}]; ports: the case ports and default.",
	"Delay":        "config.seconds or config.until. Port out.",
	"WaitForEvent": "Waits for an event: config.eventName, timeoutSeconds. Ports received, timeout.",
	"Approval":     "Waits for people: config.title, approverRoles, timeoutSeconds. Ports approved, rejected, timeout.",
	"ForEach":      "config.items with config.workflowId, or body: the steps run per item. Ports done, error.",
	"SubWorkflow":  "Runs another workflow: config.workflowId. Ports success, error.",
	"Agent":        "An AI agent that uses jobs, workflows and MCP tools until it answers.",
	"Transform":    "JSONata, filter, map or aggregate over earlier results, in the engine.",
	"KvStore":      "Reads, sets, increments or deletes a key/value entry, in the engine.",
	"FileData":     "Reads a CSV, Excel or JSON file into rows, or writes rows to one.",
	"Knowledge":    "Adds to, searches or removes from a knowledge base.",
	"TryCatch":     "body: the steps it tries; takes its error port when one fails. Ports success, error.",
}

// canBeDisabled says whether a step of the node type can be turned off.
func canBeDisabled(typ string) bool { return typ != "Condition" && typ != "Switch" && typ != "Merge" }

// canHoldBody says whether a step of the node type can hold steps.
func canHoldBody(typ string) bool { return typ == "ForEach" || typ == "TryCatch" }

// nodeTypeName turns a node type written by name or by its API value into its canonical name.
func nodeTypeName(field, value string) (string, error) {
	for _, n := range client.WorkflowNodeTypes {
		if strings.EqualFold(n, value) {
			return n, nil
		}
	}
	if i, err := strconv.Atoi(value); err == nil {
		if n := client.WorkflowNodeTypeName(i); n != "" {
			return n, nil
		}
	}
	return "", fmt.Errorf("%s %q is not one of %s", field, value, strings.Join(client.WorkflowNodeTypes, ", "))
}

var defaultPolicy = map[string]any{"maxAttempts": float64(1), "backoff": "fixed", "backoffSeconds": float64(0), "retryOn": "any"}

var stepKeyPattern = regexp.MustCompile(`^[a-z][a-z0-9_]{0,49}$`)

// limitNamePattern is the form of the names of concurrency groups and rate limits.
var limitNamePattern = regexp.MustCompile(`^[a-z0-9][a-z0-9._-]{0,99}$`)

const limitNameRule = "use lower case letters, digits, '-', '_' and '.', starting with a letter or digit (at most 100 characters)"

func parseWorkflow(node *yaml.Node, doc rawDocument, where string) (Workflow, error) {
	name := strings.TrimSpace(doc.Metadata.Name)
	if name == "" {
		return Workflow{}, fmt.Errorf("%s: metadata.name is required", where)
	}
	where = fmt.Sprintf("%s, workflow %q", where, name)
	specNode := findKey(node, "spec")
	if specNode == nil {
		return Workflow{}, fmt.Errorf("%s: spec is required", where)
	}
	// Decoding the spec on its own with KnownFields turns a misspelt key into an error instead of a silently
	// ignored field.
	raw, err := yaml.Marshal(specNode)
	if err != nil {
		return Workflow{}, fmt.Errorf("%s: %w", where, err)
	}
	dec := yaml.NewDecoder(bytes.NewReader(raw))
	dec.KnownFields(true)
	var s WorkflowSpec
	if err := dec.Decode(&s); err != nil {
		return Workflow{}, fmt.Errorf("%s: spec: %w", where, err)
	}
	w := Workflow{Name: name, Spec: s, Source: where}
	if err := normalizeWorkflow(&w.Spec); err != nil {
		return Workflow{}, fmt.Errorf("%s: %w", where, err)
	}
	if err := validateWorkflow(&w.Spec); err != nil {
		return Workflow{}, fmt.Errorf("%s: %w", where, err)
	}
	return w, nil
}

func findKey(node *yaml.Node, key string) *yaml.Node {
	m := node
	if m.Kind == yaml.DocumentNode && len(m.Content) > 0 {
		m = m.Content[0]
	}
	for i := 0; i+1 < len(m.Content); i += 2 {
		if m.Content[i].Value == key {
			return m.Content[i+1]
		}
	}
	return nil
}

// normalizeWorkflow turns enum names into their canonical spelling and free-form values into plain JSON values,
// so that a value read from YAML and the same value read from the API compare equal.
func normalizeWorkflow(s *WorkflowSpec) error {
	var err error
	if s.FailureStrategy != "" {
		if s.FailureStrategy, err = enumName("failureStrategy", s.FailureStrategy, client.WorkflowFailureStrategies); err != nil {
			return err
		}
	}
	if s.Schedule != nil {
		if s.Schedule.OverlapPolicy != "" {
			if s.Schedule.OverlapPolicy, err = enumName("schedule.overlapPolicy", s.Schedule.OverlapPolicy, client.WorkflowOverlapPolicies); err != nil {
				return err
			}
		}
		if s.Schedule.Input, err = jsonValue(s.Schedule.Input); err != nil {
			return fmt.Errorf("schedule.input: %w", err)
		}
	}
	if s.InputSchema, err = jsonValue(s.InputSchema); err != nil {
		return fmt.Errorf("inputSchema: %w", err)
	}
	if s.Notes, err = jsonValue(s.Notes); err != nil {
		return fmt.Errorf("notes: %w", err)
	}
	if err := normalizeGraph(s.Steps, s.Edges); err != nil {
		return err
	}
	if s.Triggers != nil {
		for i := range *s.Triggers {
			t := &(*s.Triggers)[i]
			t.Name = strings.TrimSpace(t.Name)
			t.Secret = strings.ToLower(strings.TrimSpace(strings.TrimPrefix(strings.TrimSpace(t.Secret), SecretScheme)))
			if t.Kind == "" {
				t.Kind = defaultTriggerKind
			}
			if t.Kind, err = enumName("trigger "+t.Name+" kind", t.Kind, TriggerKinds); err != nil {
				return err
			}
			if t.Config, err = jsonValue(t.Config); err != nil {
				return fmt.Errorf("trigger %q config: %w", t.Name, err)
			}
			t.Config = emptyToNil(t.Config)
		}
	}
	s.Tags = normalizeTags(s.Tags)
	return nil
}

func normalizeGraph(steps []WorkflowStepSpec, edges []WorkflowEdgeSpec) error {
	var err error
	for i := range steps {
		st := &steps[i]
		where := fmt.Sprintf("steps[%d]", i)
		if st.Key != "" {
			where = fmt.Sprintf("step %q", st.Key)
		}
		if st.Type != "" {
			if st.Type, err = nodeTypeName(where+" type", st.Type); err != nil {
				return err
			}
		}
		if st.Config, err = jsonValue(st.Config); err != nil {
			return fmt.Errorf("%s config: %w", where, err)
		}
		if st.Input, err = jsonValue(st.Input); err != nil {
			return fmt.Errorf("%s input: %w", where, err)
		}
		if st.Policy, err = jsonValue(st.Policy); err != nil {
			return fmt.Errorf("%s policy: %w", where, err)
		}
		if p, ok := st.Policy.(map[string]any); ok {
			for _, k := range []string{"backoff", "retryOn"} {
				if v, ok := p[k].(string); ok {
					p[k] = strings.ToLower(v)
				}
			}
		}
		if st.Body != nil {
			if err := normalizeGraph(st.Body.Steps, st.Body.Edges); err != nil {
				return err
			}
		}
	}
	for i := range edges {
		if edges[i].Config, err = jsonValue(edges[i].Config); err != nil {
			return fmt.Errorf("edge %s -> %s config: %w", edges[i].From, edges[i].To, err)
		}
	}
	return nil
}

func normalizeTags(tags []string) []string {
	var out []string
	for _, t := range tags {
		if t = strings.TrimSpace(t); t != "" {
			out = append(out, t)
		}
	}
	if len(out) == 0 {
		return nil
	}
	return uniqueSorted(out)
}

func enumName(field, value string, names []string) (string, error) {
	for _, n := range names {
		if strings.EqualFold(n, value) {
			return n, nil
		}
	}
	if i, err := strconv.Atoi(value); err == nil && i >= 0 && i < len(names) {
		return names[i], nil
	}
	return "", fmt.Errorf("%s %q is not one of %s", field, value, strings.Join(names, ", "))
}

// jsonValue converts a YAML or JSON value to what encoding/json produces for it: maps with string keys,
// []any and float64 numbers.
func jsonValue(v any) (any, error) {
	if v == nil {
		return nil, nil
	}
	b, err := json.Marshal(yamlToJSON(v))
	if err != nil {
		return nil, err
	}
	var out any
	if err := json.Unmarshal(b, &out); err != nil {
		return nil, err
	}
	return out, nil
}

func yamlToJSON(v any) any {
	switch t := v.(type) {
	case map[string]any:
		out := make(map[string]any, len(t))
		for k, x := range t {
			out[k] = yamlToJSON(x)
		}
		return out
	case map[any]any:
		out := make(map[string]any, len(t))
		for k, x := range t {
			out[fmt.Sprint(k)] = yamlToJSON(x)
		}
		return out
	case []any:
		out := make([]any, len(t))
		for i, x := range t {
			out[i] = yamlToJSON(x)
		}
		return out
	}
	return v
}

func validateWorkflow(s *WorkflowSpec) error {
	if len(s.Steps) == 0 {
		return fmt.Errorf("spec.steps needs at least one step")
	}
	if err := validateGraph(s.Steps, s.Edges, map[string]bool{}, ""); err != nil {
		return err
	}
	if s.InputSchema != nil {
		if _, ok := s.InputSchema.(map[string]any); !ok {
			return fmt.Errorf("spec.inputSchema must be a mapping (a JSON schema)")
		}
	}
	if s.Notes != nil {
		if _, ok := s.Notes.([]any); !ok {
			return fmt.Errorf("spec.notes must be a list")
		}
	}
	if s.Schedule != nil && s.Schedule.Cron != "" {
		if n := len(strings.Fields(s.Schedule.Cron)); n != 6 {
			return fmt.Errorf("spec.schedule.cron %q has %d fields; Fulow cron expressions have six, seconds first", s.Schedule.Cron, n)
		}
	}
	if s.Schedule != nil {
		if len(s.Schedule.ConcurrencyKey) > 500 {
			return fmt.Errorf("spec.schedule.concurrencyKey is longer than 500 characters")
		}
		if g := s.Schedule.ConcurrencyGroup; g != "" && !limitNamePattern.MatchString(g) {
			return fmt.Errorf("spec.schedule.concurrencyGroup %q: %s", g, limitNameRule)
		}
	}
	if s.Triggers != nil {
		seen := map[string]bool{}
		for _, t := range *s.Triggers {
			if t.Name == "" {
				return fmt.Errorf("every trigger needs a name; apply matches triggers by name")
			}
			if seen[t.Name] {
				return fmt.Errorf("trigger %q is defined twice", t.Name)
			}
			seen[t.Name] = true
			if _, err := TriggerConfigToAPI(t.Config); err != nil {
				return fmt.Errorf("trigger %q: %w", t.Name, err)
			}
		}
	}
	return nil
}

// validateGraph checks the steps and edges of the workflow or of a body. keys collects every key, since keys are
// unique across the bodies too. parent is the key of the step holding the body, or "".
func validateGraph(steps []WorkflowStepSpec, edges []WorkflowEdgeSpec, keys map[string]bool, parent string) error {
	local := map[string]bool{}
	for i, st := range steps {
		if st.Key == "" {
			if parent != "" {
				return fmt.Errorf("step %q: body.steps[%d].key is required", parent, i)
			}
			return fmt.Errorf("spec.steps[%d].key is required; edges and apply refer to steps by key", i)
		}
		if !stepKeyPattern.MatchString(st.Key) {
			return fmt.Errorf("step key %q must start with a lowercase letter and hold only lowercase letters, digits and _ (at most 50)", st.Key)
		}
		if keys[st.Key] {
			return fmt.Errorf("step key %q is used twice", st.Key)
		}
		keys[st.Key] = true
		local[st.Key] = true
		typ := st.Type
		if typ == "" {
			typ = defaultNodeType
		}
		var config map[string]any
		if st.Config != nil {
			m, ok := st.Config.(map[string]any)
			if !ok {
				return fmt.Errorf("step %q: config must be a mapping", st.Key)
			}
			config = m
		}
		_, inline := config[inlineConfigKey].(map[string]any)
		switch {
		case typ == "Task" && st.Job == "" && !inline:
			return fmt.Errorf("step %q is a Task and needs job: the display name of the job it runs (or config.inline with a workerId and jobType)", st.Key)
		case typ == "Task" && st.Job != "" && inline:
			return fmt.Errorf("step %q: a Task runs either a job or config.inline, not both", st.Key)
		case typ == "Task" && inline && parent != "":
			return fmt.Errorf("step %q: a step inside a body runs a job; give it job instead of config.inline", st.Key)
		case typ != "Task" && st.Job != "":
			return fmt.Errorf("step %q is a %s step; only Task steps run a job", st.Key, typ)
		}
		if st.Policy != nil {
			if _, ok := st.Policy.(map[string]any); !ok {
				return fmt.Errorf("step %q: policy must be a mapping", st.Key)
			}
		}
		if st.Disabled && !canBeDisabled(typ) {
			return fmt.Errorf("step %q: a %s chooses or joins paths and cannot be disabled", st.Key, typ)
		}
		if _, ok := config[bodyConfigKey]; ok {
			return fmt.Errorf("step %q: write the steps inside it under body:, not config.body", st.Key)
		}
		if st.Body != nil && !canHoldBody(typ) {
			return fmt.Errorf("step %q: only a ForEach or a TryCatch holds steps (body)", st.Key)
		}
		if typ == "TryCatch" && st.Body == nil {
			return fmt.Errorf("step %q: a TryCatch needs a body with the steps it tries", st.Key)
		}
		if st.Body != nil {
			if len(st.Body.Steps) == 0 {
				return fmt.Errorf("step %q: its body needs at least one step", st.Key)
			}
			if len(st.Body.Steps) > maxBodySteps {
				return fmt.Errorf("step %q: a body holds at most %d steps", st.Key, maxBodySteps)
			}
			if err := validateGraph(st.Body.Steps, st.Body.Edges, keys, st.Key); err != nil {
				return err
			}
		}
	}
	in := ""
	if parent != "" {
		in = fmt.Sprintf(" in the body of %q", parent)
	}
	for _, e := range edges {
		if !local[e.From] {
			return fmt.Errorf("edge from %q: no step%s has that key", e.From, in)
		}
		if !local[e.To] {
			return fmt.Errorf("edge to %q: no step%s has that key", e.To, in)
		}
	}
	return nil
}

// FromAPIWorkflow builds the spec of a workflow read from the server, with its triggers. Bookkeeping tags (the
// managed tag and the applied fingerprint) are left out; Applied returns the fingerprint.
func FromAPIWorkflow(w *client.Workflow, triggers []client.WorkflowTrigger, managedTag string) (Workflow, error) {
	return FromAPIWorkflowJobs(w, triggers, managedTag, nil)
}

// FromAPIWorkflowJobs is FromAPIWorkflow with the display names of jobs by id, for the steps inside bodies: the API
// names the jobs of top-level steps only.
func FromAPIWorkflowJobs(w *client.Workflow, triggers []client.WorkflowTrigger, managedTag string, jobNames map[string]string) (Workflow, error) {
	out := Workflow{Name: w.Name, Source: "server workflow " + w.ID}
	s := &out.Spec
	s.Description = w.Description
	for _, t := range client.SplitTags(w.Tags) {
		if t == managedTag || strings.HasPrefix(t, AppliedTagPrefix) {
			continue
		}
		s.Tags = append(s.Tags, t)
	}
	active := w.IsActive
	s.Active = &active
	var err error
	if s.FailureStrategy, err = apiEnum(w.FailureStrategy, client.WorkflowFailureStrategies, defaultFailureStrategy); err != nil {
		return out, fmt.Errorf("workflow %q: failureStrategy: %w", w.Name, err)
	}
	s.MaxStepRetries = intPtr(w.MaxStepRetries)
	s.MaxRetryAfter = intPtr(w.MaxRetryAfter)
	s.TimeoutSeconds = w.TimeoutSeconds
	s.ExposeAsTool = boolPtr(w.ExposeAsTool)
	sch := &WorkflowSchedule{Cron: w.CronExpression, TimeZone: w.TimeZoneID, MaxConcurrentRuns: w.MaxConcurrentRuns, DeadlineSeconds: w.DeadlineSeconds,
		ConcurrencyKey: w.ConcurrencyKey, ConcurrencyGroup: w.ConcurrencyGroup}
	if sch.OverlapPolicy, err = apiEnum(w.OverlapPolicy, client.WorkflowOverlapPolicies, defaultOverlapPolicy); err != nil {
		return out, fmt.Errorf("workflow %q: overlapPolicy: %w", w.Name, err)
	}
	if sch.Input, err = rawJSON(w.ScheduleInput); err != nil {
		return out, fmt.Errorf("workflow %q: scheduleInput: %w", w.Name, err)
	}
	s.Schedule = sch
	if s.InputSchema, err = rawJSON(w.InputSchema); err != nil {
		return out, err
	}
	if s.Notes, err = rawJSON(w.Notes); err != nil {
		return out, err
	}
	names := map[string]string{}
	for id, n := range jobNames {
		names[strings.ToLower(id)] = n
	}
	for _, st := range w.Steps {
		if st.JobID != nil && st.JobDisplayName != "" {
			names[strings.ToLower(*st.JobID)] = st.JobDisplayName
		}
	}
	used := map[string]bool{}
	if s.Steps, s.Edges, err = graphFromAPI(w.Steps, w.Edges, names, used, true); err != nil {
		return out, fmt.Errorf("workflow %q: %w", w.Name, err)
	}
	if triggers != nil {
		list := make([]WorkflowTriggerSpec, 0, len(triggers))
		for _, t := range triggers {
			enabled := t.IsEnabled
			kind, err := apiEnum(t.Kind, TriggerKinds, defaultTriggerKind)
			if err != nil {
				return out, fmt.Errorf("workflow %q trigger %q kind: %w", w.Name, t.Name, err)
			}
			config, err := rawJSON(t.Config)
			if err != nil {
				return out, fmt.Errorf("workflow %q trigger %q config: %w", w.Name, t.Name, err)
			}
			list = append(list, WorkflowTriggerSpec{
				Name: t.Name, Kind: kind, Config: TriggerConfigFromAPI(config), Enabled: &enabled, Secret: t.SecretName,
				ResponseTimeoutSeconds: t.ResponseTimeoutSeconds, RateLimitPerMinute: intPtr(t.RateLimitPerMinute),
			})
		}
		s.Triggers = &list
	}
	if err := normalizeWorkflow(s); err != nil {
		return out, fmt.Errorf("workflow %q: %w", w.Name, err)
	}
	return out, nil
}

// graphFromAPI builds the steps and edges of the workflow or of a body. top says whether the steps are the
// workflow's own, whose jobs the API names.
func graphFromAPI(apiSteps []client.WorkflowStep, apiEdges []client.WorkflowEdge, jobNames map[string]string, used map[string]bool, top bool) ([]WorkflowStepSpec, []WorkflowEdgeSpec, error) {
	steps := append([]client.WorkflowStep(nil), apiSteps...)
	sort.SliceStable(steps, func(i, j int) bool { return steps[i].Order < steps[j].Order })
	keyOf := map[string]string{}
	for _, st := range steps {
		if st.Key != "" {
			used[st.Key] = true
		}
	}
	var out []WorkflowStepSpec
	for _, st := range steps {
		key := st.Key
		if key == "" {
			// Steps made before keys existed get one derived from their name; apply writes it back.
			key = uniqueKey(slug(st.StepName), used)
		}
		keyOf[strings.ToLower(st.ID)] = key
		typ, err := apiNodeType(st.NodeType)
		if err != nil {
			return nil, nil, fmt.Errorf("step %q: %w", key, err)
		}
		ss := WorkflowStepSpec{Key: key, Name: st.StepName, Type: typ, DelaySeconds: st.DelaySeconds, Disabled: st.Disabled}
		if typ == "Task" && st.JobID != nil {
			ss.Job = st.JobDisplayName
			if !top || ss.Job == "" {
				ss.Job = jobNames[strings.ToLower(*st.JobID)]
			}
			if ss.Job == "" {
				ss.Job = "(missing job " + *st.JobID + ")"
			}
		}
		if ss.Config, err = rawJSON(st.Config); err != nil {
			return nil, nil, err
		}
		if canHoldBody(typ) {
			if cfg, ok := ss.Config.(map[string]any); ok && cfg[bodyConfigKey] != nil {
				body, err := apiBody(cfg[bodyConfigKey])
				if err != nil {
					return nil, nil, fmt.Errorf("step %q: %w", key, err)
				}
				bs, be, err := graphFromAPI(body.Steps, body.Edges, jobNames, used, false)
				if err != nil {
					return nil, nil, err
				}
				ss.Body = &WorkflowBodySpec{Steps: bs, Edges: be}
				rest := map[string]any{}
				for k, v := range cfg {
					if k != bodyConfigKey {
						rest[k] = v
					}
				}
				ss.Config = emptyToNil(rest)
			}
		}
		if ss.Input, err = rawJSON(st.Input); err != nil {
			return nil, nil, err
		}
		if ss.Policy, err = rawJSON(st.Policy); err != nil {
			return nil, nil, err
		}
		if st.PositionX != nil || st.PositionY != nil {
			ss.Position = &Position{X: deref(st.PositionX), Y: deref(st.PositionY)}
		}
		out = append(out, ss)
	}
	var edges []WorkflowEdgeSpec
	for _, e := range apiEdges {
		es := WorkflowEdgeSpec{
			From: keyOf[strings.ToLower(e.SourceStepID)], To: keyOf[strings.ToLower(e.TargetStepID)],
			FromPort: e.SourcePort, ToPort: e.TargetPort, Label: e.Label, Order: e.Order,
		}
		if strings.TrimSpace(e.EdgeConfigJSON) != "" {
			var v any
			if json.Unmarshal([]byte(e.EdgeConfigJSON), &v) == nil {
				es.Config = v
			} else {
				es.Config = e.EdgeConfigJSON
			}
		}
		edges = append(edges, es)
	}
	return out, edges, nil
}

// apiBodyDef is the body of a ForEach or TryCatch step as the API stores it in config.body.
type apiBodyDef struct {
	Steps []client.WorkflowStep `json:"steps"`
	Edges []client.WorkflowEdge `json:"edges"`
}

func apiBody(v any) (*apiBodyDef, error) {
	b, err := json.Marshal(v)
	if err != nil {
		return nil, err
	}
	var body apiBodyDef
	if err := json.Unmarshal(b, &body); err != nil {
		return nil, fmt.Errorf("config.body: %w", err)
	}
	return &body, nil
}

// apiBodySteps returns the steps inside the bodies of the steps, at any depth.
func apiBodySteps(steps []client.WorkflowStep) []client.WorkflowStep {
	var out []client.WorkflowStep
	for _, st := range steps {
		var cfg map[string]any
		if json.Unmarshal(st.Config, &cfg) != nil || cfg[bodyConfigKey] == nil {
			continue
		}
		body, err := apiBody(cfg[bodyConfigKey])
		if err != nil {
			continue
		}
		out = append(out, body.Steps...)
		out = append(out, apiBodySteps(body.Steps)...)
	}
	return out
}

func apiNodeType(raw json.RawMessage) (string, error) {
	s := strings.TrimSpace(string(raw))
	if s == "" || s == "null" {
		return defaultNodeType, nil
	}
	if i, err := strconv.Atoi(s); err == nil {
		if n := client.WorkflowNodeTypeName(i); n != "" {
			return n, nil
		}
		return "", fmt.Errorf("unknown node type %d", i)
	}
	var str string
	if err := json.Unmarshal(raw, &str); err != nil {
		return "", err
	}
	return nodeTypeName("node type", str)
}

// flatStep is a step with the key of the step whose body holds it ("" at the top).
type flatStep struct {
	WorkflowStepSpec
	Parent string
}

// flattenSteps lists the steps and the steps inside their bodies, at any depth, each without its body.
func flattenSteps(steps []WorkflowStepSpec, parent string) []flatStep {
	var out []flatStep
	for _, st := range steps {
		body := st.Body
		st.Body = nil
		out = append(out, flatStep{WorkflowStepSpec: st, Parent: parent})
		if body != nil {
			out = append(out, flattenSteps(body.Steps, st.Key)...)
		}
	}
	return out
}

// Applied returns the fingerprint apply recorded on the workflow, or "".
func Applied(tags string) string {
	for _, t := range client.SplitTags(tags) {
		if strings.HasPrefix(t, AppliedTagPrefix) {
			return strings.TrimPrefix(t, AppliedTagPrefix)
		}
	}
	return ""
}

func apiEnum(raw json.RawMessage, names []string, def string) (string, error) {
	s := strings.TrimSpace(string(raw))
	if s == "" || s == "null" {
		return def, nil
	}
	if i, err := strconv.Atoi(s); err == nil {
		if i < 0 || i >= len(names) {
			return "", fmt.Errorf("unknown value %d", i)
		}
		return names[i], nil
	}
	var str string
	if err := json.Unmarshal(raw, &str); err != nil {
		return "", err
	}
	return enumName("value", str, names)
}

func rawJSON(raw json.RawMessage) (any, error) {
	s := strings.TrimSpace(string(raw))
	if s == "" || s == "null" {
		return nil, nil
	}
	var v any
	if err := json.Unmarshal(raw, &v); err != nil {
		return nil, err
	}
	return v, nil
}

func slug(name string) string {
	var b strings.Builder
	for _, r := range strings.ToLower(name) {
		switch {
		case r >= 'a' && r <= 'z', r >= '0' && r <= '9':
			b.WriteRune(r)
		case b.Len() > 0 && !strings.HasSuffix(b.String(), "_"):
			b.WriteByte('_')
		}
	}
	s := strings.Trim(b.String(), "_")
	if s == "" || s[0] < 'a' || s[0] > 'z' {
		s = "step_" + s
	}
	if len(s) > 45 {
		s = strings.TrimRight(s[:45], "_")
	}
	return s
}

func uniqueKey(base string, used map[string]bool) string {
	key := base
	for i := 2; used[key]; i++ {
		key = fmt.Sprintf("%s_%d", base, i)
	}
	used[key] = true
	return key
}

func intPtr(i int) *int { return &i }

func boolPtr(b bool) *bool { return &b }

func deref(f *float64) float64 {
	if f == nil {
		return 0
	}
	return *f
}

// Canonical returns the spec with every default filled in and every empty value removed, so that two specs
// that mean the same thing are deep-equal.
func (s WorkflowSpec) Canonical() WorkflowSpec {
	c := s
	c.Tags = normalizeTags(s.Tags)
	if c.Active == nil {
		c.Active = boolPtr(true)
	}
	if c.FailureStrategy == "" {
		c.FailureStrategy = defaultFailureStrategy
	}
	if c.MaxStepRetries == nil {
		c.MaxStepRetries = intPtr(0)
	}
	if c.MaxRetryAfter == nil {
		c.MaxRetryAfter = intPtr(defaultMaxRetryAfter)
	}
	if c.ExposeAsTool == nil {
		c.ExposeAsTool = boolPtr(false)
	}
	sch := WorkflowSchedule{}
	if s.Schedule != nil {
		sch = *s.Schedule
	}
	sch.Cron = strings.TrimSpace(sch.Cron)
	sch.ConcurrencyKey = strings.TrimSpace(sch.ConcurrencyKey)
	sch.ConcurrencyGroup = strings.TrimSpace(sch.ConcurrencyGroup)
	if sch.TimeZone == "" {
		sch.TimeZone = defaultTimeZone
	}
	if sch.OverlapPolicy == "" {
		sch.OverlapPolicy = defaultOverlapPolicy
	}
	sch.Input = emptyToNil(sch.Input)
	c.Schedule = &sch
	c.InputSchema = emptyToNil(s.InputSchema)
	c.Notes = emptyToNil(s.Notes)
	c.Steps, c.Edges = canonicalGraph(s.Steps, s.Edges)
	if s.Triggers != nil {
		list := make([]WorkflowTriggerSpec, len(*s.Triggers))
		copy(list, *s.Triggers)
		for i := range list {
			if list[i].Enabled == nil {
				list[i].Enabled = boolPtr(true)
			}
			if list[i].RateLimitPerMinute == nil {
				list[i].RateLimitPerMinute = intPtr(defaultRateLimit)
			}
			if list[i].Kind == "" {
				list[i].Kind = defaultTriggerKind
			}
			list[i].Config = emptyToNil(list[i].Config)
		}
		sort.Slice(list, func(i, j int) bool { return list[i].Name < list[j].Name })
		c.Triggers = &list
	}
	return c
}

// Minimal is the opposite of Canonical: it drops every value that equals the default, for short exported files.
func (s WorkflowSpec) Minimal() WorkflowSpec {
	c := s.Canonical()
	// Edges keep their order, which is the order the server and the file list them in.
	c.Edges = nil
	for _, e := range s.Edges {
		e.Config = emptyToNil(e.Config)
		c.Edges = append(c.Edges, e)
	}
	if *c.Active {
		c.Active = nil
	}
	if c.FailureStrategy == defaultFailureStrategy {
		c.FailureStrategy = ""
	}
	if *c.MaxStepRetries == 0 {
		c.MaxStepRetries = nil
	}
	if *c.MaxRetryAfter == defaultMaxRetryAfter {
		c.MaxRetryAfter = nil
	}
	if !*c.ExposeAsTool {
		c.ExposeAsTool = nil
	}
	sch := *c.Schedule
	if sch.TimeZone == defaultTimeZone {
		sch.TimeZone = ""
	}
	if sch.OverlapPolicy == defaultOverlapPolicy {
		sch.OverlapPolicy = ""
	}
	if reflect.DeepEqual(sch, WorkflowSchedule{}) {
		c.Schedule = nil
	} else {
		c.Schedule = &sch
	}
	minimalSteps(c.Steps, s.Steps)
	if c.Triggers != nil {
		for i := range *c.Triggers {
			t := &(*c.Triggers)[i]
			if *t.Enabled {
				t.Enabled = nil
			}
			if *t.RateLimitPerMinute == defaultRateLimit {
				t.RateLimitPerMinute = nil
			}
			if t.Kind == defaultTriggerKind {
				t.Kind = ""
			}
		}
	}
	return c
}

func canonicalGraph(steps []WorkflowStepSpec, edges []WorkflowEdgeSpec) ([]WorkflowStepSpec, []WorkflowEdgeSpec) {
	outSteps := make([]WorkflowStepSpec, len(steps))
	for i, st := range steps {
		if st.Type == "" {
			st.Type = defaultNodeType
		}
		if st.Name == "" {
			st.Name = st.Key
		}
		st.Config = emptyToNil(st.Config)
		st.Input = emptyToNil(st.Input)
		st.Policy = canonicalPolicy(st.Policy)
		if st.Body != nil {
			bs, be := canonicalGraph(st.Body.Steps, st.Body.Edges)
			st.Body = &WorkflowBodySpec{Steps: bs, Edges: be}
		}
		outSteps[i] = st
	}
	outEdges := append([]WorkflowEdgeSpec(nil), edges...)
	for i := range outEdges {
		outEdges[i].Config = emptyToNil(outEdges[i].Config)
	}
	sort.SliceStable(outEdges, func(i, j int) bool { return edgeID(outEdges[i]) < edgeID(outEdges[j]) })
	if len(outEdges) == 0 {
		outEdges = nil
	}
	return outSteps, outEdges
}

// minimalSteps drops the default values of steps, in place; edges keep the order of the original spec.
func minimalSteps(steps []WorkflowStepSpec, original []WorkflowStepSpec) {
	for i := range steps {
		st := &steps[i]
		if st.Type == defaultNodeType {
			st.Type = ""
		}
		if st.Name == st.Key {
			st.Name = ""
		}
		if p, ok := st.Policy.(map[string]any); ok {
			trimmed := map[string]any{}
			for k, v := range p {
				if d, isDefault := defaultPolicy[k]; !isDefault || !reflect.DeepEqual(d, v) {
					trimmed[k] = v
				}
			}
			if len(trimmed) == 0 {
				st.Policy = nil
			} else {
				st.Policy = trimmed
			}
		}
		if st.Body != nil {
			var orig *WorkflowBodySpec
			if i < len(original) {
				orig = original[i].Body
			}
			if orig != nil {
				st.Body.Edges = nil
				for _, e := range orig.Edges {
					e.Config = emptyToNil(e.Config)
					st.Body.Edges = append(st.Body.Edges, e)
				}
				minimalSteps(st.Body.Steps, orig.Steps)
			} else {
				minimalSteps(st.Body.Steps, nil)
			}
		}
	}
}

// mapSteps calls f on every step and every step inside a body, at any depth, and returns the changed copy.
func mapSteps(steps []WorkflowStepSpec, f func(*WorkflowStepSpec)) []WorkflowStepSpec {
	if steps == nil {
		return nil
	}
	out := append([]WorkflowStepSpec(nil), steps...)
	for i := range out {
		f(&out[i])
		if out[i].Body != nil {
			b := *out[i].Body
			b.Steps = mapSteps(b.Steps, f)
			out[i].Body = &b
		}
	}
	return out
}

func canonicalPolicy(p any) any {
	m, ok := p.(map[string]any)
	if p == nil || ok {
		out := map[string]any{}
		for k, v := range defaultPolicy {
			out[k] = v
		}
		for k, v := range m {
			if v != nil {
				out[k] = v
			}
		}
		return out
	}
	return p
}

func emptyToNil(v any) any {
	switch t := v.(type) {
	case map[string]any:
		if len(t) == 0 {
			return nil
		}
	case []any:
		if len(t) == 0 {
			return nil
		}
	case string:
		if t == "" {
			return nil
		}
	}
	return v
}

func edgeID(e WorkflowEdgeSpec) string {
	return fmt.Sprintf("%s\x00%s\x00%s\x00%s\x00%08d", e.From, e.To, e.FromPort, e.ToPort, e.Order)
}

// KeepUnmanaged copies from the server what the file leaves to the server: step positions, canvas notes and
// triggers, when the file does not set them.
func (s WorkflowSpec) KeepUnmanaged(current *WorkflowSpec) WorkflowSpec {
	out := s
	if current == nil {
		return out
	}
	if out.Notes == nil {
		out.Notes = current.Notes
	}
	if out.Triggers == nil {
		out.Triggers = current.Triggers
	}
	pos := map[string]*Position{}
	for _, st := range flattenSteps(current.Steps, "") {
		pos[st.Key] = st.Position
	}
	out.Steps = mapSteps(s.Steps, func(st *WorkflowStepSpec) {
		if st.Position == nil {
			st.Position = pos[st.Key]
		}
	})
	return out
}

// Fingerprint records what apply left on the server, in three parts: the workflow without step positions, notes
// and triggers; the notes; and the triggers. The next apply compares only the parts the file manages, so editing
// notes or triggers the file leaves alone, or moving steps in the designer, is not a conflict.
func (s WorkflowSpec) Fingerprint() string {
	c := s.Canonical()
	notes, triggers := c.Notes, c.Triggers
	c.Notes, c.Triggers = nil, nil
	if !*c.ExposeAsTool {
		// Left out when off, so fingerprints recorded before the field existed still match.
		c.ExposeAsTool = nil
	}
	c.Steps = mapSteps(c.Steps, func(st *WorkflowStepSpec) { st.Position = nil })
	return hash(c) + "." + hash(notes) + "." + hash(triggers)
}

// ConflictWith says how the server's spec s differs from the fingerprint apply recorded, in the parts file
// manages; "" means it does not.
func (s WorkflowSpec) ConflictWith(recorded string, file *WorkflowSpec) string {
	want := strings.Split(recorded, ".")
	have := strings.Split(s.Fingerprint(), ".")
	if len(want) != len(have) {
		return "its applied fingerprint tag is not one this version of apply wrote"
	}
	switch {
	case want[0] != have[0]:
		return "it was changed on the server since the last apply"
	case file.Notes != nil && want[1] != have[1]:
		return "its notes were changed on the server since the last apply"
	case file.Triggers != nil && want[2] != have[2]:
		return "its triggers were changed on the server since the last apply"
	}
	return ""
}

func hash(v any) string {
	b, _ := json.Marshal(v)
	sum := sha256.Sum256(b)
	return hex.EncodeToString(sum[:])[:8]
}

// EncodeWorkflowNode returns the YAML of a workflow document.
func workflowNode(w Workflow, withHeader bool) (*yaml.Node, error) {
	var specNode yaml.Node
	if err := specNode.Encode(w.Spec.Minimal()); err != nil {
		return nil, err
	}
	var pairs []any
	if withHeader {
		pairs = append(pairs, "apiVersion", scalar(APIVersion), "kind", scalar(KindWorkflow))
	}
	pairs = append(pairs, "metadata", mapping("name", scalar(w.Name)), "spec", &specNode)
	return mapping(pairs...), nil
}
