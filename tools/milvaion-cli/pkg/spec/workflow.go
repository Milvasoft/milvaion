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

	"github.com/Milvasoft/milvaion/tools/milvaion-cli/pkg/client"
)

// KindWorkflow is a workflow document.
const KindWorkflow = "Workflow"

// AppliedTagPrefix starts the tag apply writes on a workflow it changed. The rest of the tag is a fingerprint of
// what apply left on the server, so the next apply can tell whether somebody changed the workflow in between.
const AppliedTagPrefix = "milvaion-applied:"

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
	Description     string            `yaml:"description,omitempty" json:"description,omitempty"`
	Tags            []string          `yaml:"tags,omitempty" json:"tags,omitempty"`
	Active          *bool             `yaml:"active,omitempty" json:"active,omitempty"`
	FailureStrategy string            `yaml:"failureStrategy,omitempty" json:"failureStrategy,omitempty"`
	MaxStepRetries  *int              `yaml:"maxStepRetries,omitempty" json:"maxStepRetries,omitempty"`
	MaxRetryAfter   *int              `yaml:"maxRetryAfter,omitempty" json:"maxRetryAfter,omitempty"`
	TimeoutSeconds  *int              `yaml:"timeoutSeconds,omitempty" json:"timeoutSeconds,omitempty"`
	Schedule        *WorkflowSchedule `yaml:"schedule,omitempty" json:"schedule,omitempty"`
	InputSchema     any               `yaml:"inputSchema,omitempty" json:"inputSchema,omitempty"`
	// Notes are the notes on the designer's canvas. Leaving them out keeps the server's.
	Notes    any                    `yaml:"notes,omitempty" json:"notes,omitempty"`
	Steps    []WorkflowStepSpec     `yaml:"steps" json:"steps"`
	Edges    []WorkflowEdgeSpec     `yaml:"edges,omitempty" json:"edges,omitempty"`
	Triggers *[]WorkflowTriggerSpec `yaml:"triggers,omitempty" json:"triggers,omitempty"`
}

// WorkflowSchedule starts runs on a cron schedule.
type WorkflowSchedule struct {
	Cron              string `yaml:"cron,omitempty" json:"cron,omitempty"`
	TimeZone          string `yaml:"timeZone,omitempty" json:"timeZone,omitempty"`
	OverlapPolicy     string `yaml:"overlapPolicy,omitempty" json:"overlapPolicy,omitempty"`
	MaxConcurrentRuns *int   `yaml:"maxConcurrentRuns,omitempty" json:"maxConcurrentRuns,omitempty"`
	DeadlineSeconds   *int   `yaml:"deadlineSeconds,omitempty" json:"deadlineSeconds,omitempty"`
	Input             any    `yaml:"input,omitempty" json:"input,omitempty"`
}

// WorkflowStepSpec is one node of the graph.
type WorkflowStepSpec struct {
	// Key identifies the step inside the workflow. Edges, expressions and apply use it.
	Key  string `yaml:"key" json:"key"`
	Name string `yaml:"name,omitempty" json:"name,omitempty"`
	Type string `yaml:"type,omitempty" json:"type,omitempty"`
	// Job is the display name of the job a Task step runs.
	Job          string    `yaml:"job,omitempty" json:"job,omitempty"`
	Config       any       `yaml:"config,omitempty" json:"config,omitempty"`
	Input        any       `yaml:"input,omitempty" json:"input,omitempty"`
	Policy       any       `yaml:"policy,omitempty" json:"policy,omitempty"`
	DelaySeconds int       `yaml:"delaySeconds,omitempty" json:"delaySeconds,omitempty"`
	Position     *Position `yaml:"position,omitempty" json:"position,omitempty"`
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
)

var defaultPolicy = map[string]any{"maxAttempts": float64(1), "backoff": "fixed", "backoffSeconds": float64(0), "retryOn": "any"}

var stepKeyPattern = regexp.MustCompile(`^[a-z][a-z0-9_]{0,49}$`)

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
	for i := range s.Steps {
		st := &s.Steps[i]
		where := fmt.Sprintf("steps[%d]", i)
		if st.Key != "" {
			where = fmt.Sprintf("step %q", st.Key)
		}
		if st.Type != "" {
			if st.Type, err = enumName(where+" type", st.Type, client.WorkflowNodeTypes); err != nil {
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
	}
	for i := range s.Edges {
		if s.Edges[i].Config, err = jsonValue(s.Edges[i].Config); err != nil {
			return fmt.Errorf("edge %s -> %s config: %w", s.Edges[i].From, s.Edges[i].To, err)
		}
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
	keys := map[string]bool{}
	for i, st := range s.Steps {
		if st.Key == "" {
			return fmt.Errorf("spec.steps[%d].key is required; edges and apply refer to steps by key", i)
		}
		if !stepKeyPattern.MatchString(st.Key) {
			return fmt.Errorf("step key %q must start with a lowercase letter and hold only lowercase letters, digits and _ (at most 50)", st.Key)
		}
		if keys[st.Key] {
			return fmt.Errorf("step key %q is used twice", st.Key)
		}
		keys[st.Key] = true
		typ := st.Type
		if typ == "" {
			typ = defaultNodeType
		}
		if typ == "Task" && st.Job == "" {
			return fmt.Errorf("step %q is a Task and needs job: the display name of the job it runs", st.Key)
		}
		if typ != "Task" && st.Job != "" {
			return fmt.Errorf("step %q is a %s step; only Task steps run a job", st.Key, typ)
		}
		if st.Config != nil {
			if _, ok := st.Config.(map[string]any); !ok {
				return fmt.Errorf("step %q: config must be a mapping", st.Key)
			}
		}
		if st.Policy != nil {
			if _, ok := st.Policy.(map[string]any); !ok {
				return fmt.Errorf("step %q: policy must be a mapping", st.Key)
			}
		}
	}
	for _, e := range s.Edges {
		if !keys[e.From] {
			return fmt.Errorf("edge from %q: no step has that key", e.From)
		}
		if !keys[e.To] {
			return fmt.Errorf("edge to %q: no step has that key", e.To)
		}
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
			return fmt.Errorf("spec.schedule.cron %q has %d fields; Milvaion cron expressions have six, seconds first", s.Schedule.Cron, n)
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

// FromAPIWorkflow builds the spec of a workflow read from the server, with its triggers. Bookkeeping tags (the
// managed tag and the applied fingerprint) are left out; Applied returns the fingerprint.
func FromAPIWorkflow(w *client.Workflow, triggers []client.WorkflowTrigger, managedTag string) (Workflow, error) {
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
	sch := &WorkflowSchedule{Cron: w.CronExpression, TimeZone: w.TimeZoneID, MaxConcurrentRuns: w.MaxConcurrentRuns, DeadlineSeconds: w.DeadlineSeconds}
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
	steps := append([]client.WorkflowStep(nil), w.Steps...)
	sort.SliceStable(steps, func(i, j int) bool { return steps[i].Order < steps[j].Order })
	keyOf := map[string]string{}
	used := map[string]bool{}
	for _, st := range steps {
		if st.Key != "" {
			used[st.Key] = true
		}
	}
	for _, st := range steps {
		key := st.Key
		if key == "" {
			// Steps made before keys existed get one derived from their name; apply writes it back.
			key = uniqueKey(slug(st.StepName), used)
		}
		keyOf[strings.ToLower(st.ID)] = key
		typ, err := apiEnum(st.NodeType, client.WorkflowNodeTypes, defaultNodeType)
		if err != nil {
			return out, fmt.Errorf("workflow %q step %q: %w", w.Name, key, err)
		}
		ss := WorkflowStepSpec{Key: key, Name: st.StepName, Type: typ, DelaySeconds: st.DelaySeconds}
		if typ == "Task" {
			ss.Job = st.JobDisplayName
			if ss.Job == "" && st.JobID != nil {
				ss.Job = "(missing job " + *st.JobID + ")"
			}
		}
		if ss.Config, err = rawJSON(st.Config); err != nil {
			return out, err
		}
		if ss.Input, err = rawJSON(st.Input); err != nil {
			return out, err
		}
		if ss.Policy, err = rawJSON(st.Policy); err != nil {
			return out, err
		}
		if st.PositionX != nil || st.PositionY != nil {
			ss.Position = &Position{X: deref(st.PositionX), Y: deref(st.PositionY)}
		}
		s.Steps = append(s.Steps, ss)
	}
	for _, e := range w.Edges {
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
		s.Edges = append(s.Edges, es)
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
	sch := WorkflowSchedule{}
	if s.Schedule != nil {
		sch = *s.Schedule
	}
	sch.Cron = strings.TrimSpace(sch.Cron)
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
	c.Steps = make([]WorkflowStepSpec, len(s.Steps))
	for i, st := range s.Steps {
		if st.Type == "" {
			st.Type = defaultNodeType
		}
		if st.Name == "" {
			st.Name = st.Key
		}
		st.Config = emptyToNil(st.Config)
		st.Input = emptyToNil(st.Input)
		st.Policy = canonicalPolicy(st.Policy)
		c.Steps[i] = st
	}
	c.Edges = append([]WorkflowEdgeSpec(nil), s.Edges...)
	for i := range c.Edges {
		c.Edges[i].Config = emptyToNil(c.Edges[i].Config)
	}
	sort.SliceStable(c.Edges, func(i, j int) bool { return edgeID(c.Edges[i]) < edgeID(c.Edges[j]) })
	if len(c.Edges) == 0 {
		c.Edges = nil
	}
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
	for i := range c.Steps {
		st := &c.Steps[i]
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
	}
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
	for _, st := range current.Steps {
		pos[st.Key] = st.Position
	}
	out.Steps = append([]WorkflowStepSpec(nil), s.Steps...)
	for i := range out.Steps {
		if out.Steps[i].Position == nil {
			out.Steps[i].Position = pos[out.Steps[i].Key]
		}
	}
	return out
}

// Fingerprint records what apply left on the server, in three parts: the workflow without step positions, notes
// and triggers; the notes; and the triggers. The next apply compares only the parts the file manages, so editing
// notes or triggers the file leaves alone, or moving steps in the designer, is not a conflict.
func (s WorkflowSpec) Fingerprint() string {
	c := s.Canonical()
	notes, triggers := c.Notes, c.Triggers
	c.Notes, c.Triggers = nil, nil
	for i := range c.Steps {
		c.Steps[i].Position = nil
	}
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
