package spec

import (
	"context"
	"encoding/json"
	"fmt"
	"reflect"
	"slices"
	"strings"

	"github.com/Milvasoft/milvaion/tools/milvaion-cli/pkg/client"
)

// JobResolver returns the id of the job with the given display name on the target server.
type JobResolver func(ctx context.Context, displayName string) (string, error)

// JobResolverFor resolves job names with one list call, cached; call it again after creating jobs.
func JobResolverFor(c *client.Client) JobResolver { return JobResolverExcluding(c, nil) }

// JobResolverExcluding is JobResolverFor that ignores the jobs in exclude: jobs replaced in this apply, whose new
// copy has the same name and whose old copy is about to be deleted.
func JobResolverExcluding(c *client.Client, exclude map[string]string) JobResolver {
	var byName map[string][]string
	return func(ctx context.Context, name string) (string, error) {
		if byName == nil {
			rows, err := c.ListJobs(ctx, "")
			if err != nil {
				return "", fmt.Errorf("listing jobs: %w", err)
			}
			byName = map[string][]string{}
			for _, r := range rows {
				if _, old := exclude[strings.ToLower(r.ID)]; old {
					continue
				}
				if _, old := exclude[r.ID]; old {
					continue
				}
				byName[r.DisplayName] = append(byName[r.DisplayName], r.ID)
			}
		}
		ids := byName[name]
		switch len(ids) {
		case 0:
			return "", fmt.Errorf("no job is named %q on this server; define it in the files or create it first", name)
		case 1:
			return ids[0], nil
		}
		return "", fmt.Errorf("%d jobs are named %q (%s); a workflow step needs one", len(ids), name, strings.Join(ids, ", "))
	}
}

// WorkflowResult is what applying one workflow did.
type WorkflowResult struct {
	ID string
	// Tokens are the tokens of triggers created now. The server shows each only once.
	Tokens []CreatedTrigger
	// Normalised is set when the server stored the workflow differently from the file, so the next diff will
	// show a difference that apply cannot remove.
	Normalised []string
}

// CreatedTrigger is a new trigger and its one-time token.
type CreatedTrigger struct {
	Workflow string `json:"workflow"`
	Name     string `json:"name"`
	Path     string `json:"path"`
	Token    string `json:"token"`
}

// ApplyWorkflow carries out one step of a workflow plan. force discards a draft before updating.
func ApplyWorkflow(ctx context.Context, c *client.Client, s *WorkflowStep, managedTag string, jobs JobResolver, force bool) (*WorkflowResult, error) {
	res := &WorkflowResult{ID: s.ID}
	switch s.Action {
	case NoChange:
		return res, nil
	case Delete:
		return res, c.DeleteWorkflow(ctx, s.ID)
	case Create:
		body, err := createWorkflowBody(ctx, s.Name, &s.Target, jobs)
		if err != nil {
			return nil, err
		}
		body["tags"] = workflowTags(s.Target.Tags, managedTag, "")
		id, err := c.CreateWorkflow(ctx, body)
		if err != nil {
			return nil, err
		}
		res.ID = id
		if err := applyTriggers(ctx, c, id, s.Name, nil, nil, s.Target.Triggers, res); err != nil {
			return res, partial(ctx, c, res, s, managedTag, err)
		}
	case Update:
		cur := s.Current
		if cur.HasDraft && force {
			if err := c.DiscardWorkflowDraft(ctx, s.ID); err != nil {
				return res, fmt.Errorf("discarding the draft: %w", err)
			}
		}
		if !s.RecordsFingerprint {
			changes, err := updateWorkflowBody(ctx, cur, &s.Target, jobs)
			if err != nil {
				return res, err
			}
			if cur.Spec.Name != s.Name {
				changes["name"] = s.Name
			}
			if len(changes) > 0 {
				if err := c.UpdateWorkflow(ctx, s.ID, changes); err != nil {
					// The update is one transaction on the server: nothing of it was saved.
					return res, err
				}
			}
			var have *[]WorkflowTriggerSpec
			if cur.Spec.Spec.Triggers != nil {
				have = cur.Spec.Spec.Triggers
			}
			if err := applyTriggers(ctx, c, s.ID, s.Name, cur.TriggerIDs, have, s.Target.Triggers, res); err != nil {
				return res, partial(ctx, c, res, s, managedTag, err)
			}
		}
	default:
		return res, fmt.Errorf("unsupported action %s", s.Action)
	}
	return res, recordFingerprint(ctx, c, res, s, managedTag)
}

// partial records what a failed apply did change, so the next apply does not take its own writes for somebody
// else's, and returns err.
func partial(ctx context.Context, c *client.Client, res *WorkflowResult, s *WorkflowStep, managedTag string, err error) error {
	if recErr := recordFingerprint(ctx, c, res, s, managedTag); recErr != nil {
		return fmt.Errorf("%w (and %v)", err, recErr)
	}
	res.Normalised = nil
	return err
}

// recordFingerprint re-reads the workflow and writes the managed tag and the fingerprint of what is now there.
func recordFingerprint(ctx context.Context, c *client.Client, res *WorkflowResult, s *WorkflowStep, managedTag string) error {
	now, err := ReadWorkflow(ctx, c, res.ID, managedTag)
	if err != nil {
		return fmt.Errorf("reading the workflow back: %w", err)
	}
	print := now.Spec.Spec.Fingerprint()
	want := workflowTags(s.Target.Tags, managedTag, print)
	if want != strings.Join(uniqueSorted(client.SplitTags(now.Tags)), ",") {
		if err := c.UpdateWorkflow(ctx, res.ID, map[string]any{"tags": want}); err != nil {
			return fmt.Errorf("recording the applied fingerprint: %w", err)
		}
	}
	res.Normalised = DiffWorkflow(s.Target.Canonical(), now.Spec.Spec.KeepUnmanaged(nil).Canonical())
	if s.Target.Triggers == nil {
		// Triggers the file does not manage are not a difference.
		res.Normalised = slices.DeleteFunc(res.Normalised, func(l string) bool { return strings.Contains(l, " trigger ") })
	}
	return nil
}

func workflowTags(tags []string, managedTag, fingerprint string) string {
	all := append([]string(nil), tags...)
	if managedTag != "" {
		all = append(all, managedTag)
	}
	if fingerprint != "" {
		all = append(all, AppliedTagPrefix+fingerprint)
	}
	return strings.Join(uniqueSorted(all), ",")
}

func enumIndex(names []string, name string) int {
	for i, n := range names {
		if n == name {
			return i
		}
	}
	return 0
}

func settingsBody(c WorkflowSpec) map[string]any {
	return map[string]any{
		"description":       c.Description,
		"isActive":          *c.Active,
		"failureStrategy":   enumIndex(client.WorkflowFailureStrategies, c.FailureStrategy),
		"maxStepRetries":    *c.MaxStepRetries,
		"maxRetryAfter":     *c.MaxRetryAfter,
		"timeoutSeconds":    c.TimeoutSeconds,
		"cronExpression":    c.Schedule.Cron,
		"timeZoneId":        c.Schedule.TimeZone,
		"overlapPolicy":     enumIndex(client.WorkflowOverlapPolicies, c.Schedule.OverlapPolicy),
		"maxConcurrentRuns": c.Schedule.MaxConcurrentRuns,
		"deadlineSeconds":   c.Schedule.DeadlineSeconds,
		"scheduleInput":     c.Schedule.Input,
	}
}

func createWorkflowBody(ctx context.Context, name string, target *WorkflowSpec, jobs JobResolver) (map[string]any, error) {
	c := target.Canonical()
	body := settingsBody(c)
	body["name"] = name
	steps, edges, err := graphBody(ctx, target, nil, jobs)
	if err != nil {
		return nil, err
	}
	body["steps"] = steps
	body["edges"] = edges
	body["inputSchema"] = c.InputSchema
	body["notes"] = c.Notes
	return body, nil
}

func updateWorkflowBody(ctx context.Context, cur *WorkflowCurrent, target *WorkflowSpec, jobs JobResolver) (map[string]any, error) {
	want, have := target.Canonical(), cur.Spec.Spec.Canonical()
	changes := map[string]any{}
	wantSettings, haveSettings := settingsBody(want), settingsBody(have)
	for k, v := range wantSettings {
		if !reflect.DeepEqual(v, haveSettings[k]) {
			changes[k] = v
		}
	}
	// Tags are written by recordFingerprint, together with the bookkeeping tags.
	if !reflect.DeepEqual(want.InputSchema, have.InputSchema) {
		changes["inputSchema"] = want.InputSchema
	}
	if !reflect.DeepEqual(want.Notes, have.Notes) {
		changes["notes"] = want.Notes
	}
	if !reflect.DeepEqual(want.Steps, have.Steps) || !reflect.DeepEqual(want.Edges, have.Edges) {
		steps, edges, err := graphBody(ctx, target, cur.StepIDs, jobs)
		if err != nil {
			return nil, err
		}
		changes["steps"] = steps
		changes["edges"] = edges
	}
	return changes, nil
}

// graphBody builds the steps and edges of a create or update command. stepIDs maps the keys of existing steps
// to their ids: the API keeps a step whose temp id is its id, with its run history, and makes the others new.
func graphBody(ctx context.Context, target *WorkflowSpec, stepIDs map[string]string, jobs JobResolver) ([]map[string]any, []map[string]any, error) {
	tempID := func(key string) string {
		if id, ok := stepIDs[key]; ok {
			return id
		}
		return "new:" + key
	}
	steps := make([]map[string]any, 0, len(target.Steps))
	for i, st := range target.Steps {
		typ := st.Type
		if typ == "" {
			typ = defaultNodeType
		}
		name := st.Name
		if name == "" {
			name = st.Key
		}
		m := map[string]any{
			"tempId":       tempID(st.Key),
			"nodeType":     enumIndex(client.WorkflowNodeTypes, typ),
			"stepName":     name,
			"order":        i,
			"key":          st.Key,
			"config":       st.Config,
			"input":        st.Input,
			"policy":       st.Policy,
			"delaySeconds": st.DelaySeconds,
		}
		if st.Job != "" {
			id, err := jobs(ctx, st.Job)
			if err != nil {
				return nil, nil, fmt.Errorf("step %q: %w", st.Key, err)
			}
			m["jobId"] = id
		}
		if st.Position != nil {
			m["positionX"] = st.Position.X
			m["positionY"] = st.Position.Y
		}
		steps = append(steps, m)
	}
	edges := make([]map[string]any, 0, len(target.Edges))
	for i, e := range target.Edges {
		m := map[string]any{
			"tempId":       fmt.Sprintf("edge-%d", i),
			"sourceTempId": tempID(e.From),
			"targetTempId": tempID(e.To),
			"sourcePort":   e.FromPort,
			"targetPort":   e.ToPort,
			"label":        e.Label,
			"order":        e.Order,
		}
		switch v := e.Config.(type) {
		case nil:
		case string:
			m["edgeConfigJson"] = v
		default:
			b, err := json.Marshal(v)
			if err != nil {
				return nil, nil, err
			}
			m["edgeConfigJson"] = string(b)
		}
		edges = append(edges, m)
	}
	return steps, edges, nil
}

// applyTriggers makes the triggers match want. A nil want leaves them alone.
func applyTriggers(ctx context.Context, c *client.Client, workflowID, workflow string, ids map[string]string, have, want *[]WorkflowTriggerSpec, res *WorkflowResult) error {
	if want == nil {
		return nil
	}
	current := map[string]WorkflowTriggerSpec{}
	if have != nil {
		for _, t := range (WorkflowSpec{Triggers: have}).Canonical().TriggerList() {
			current[t.Name] = t
		}
	}
	for _, t := range (WorkflowSpec{Triggers: want}).Canonical().TriggerList() {
		prev, exists := current[t.Name]
		delete(current, t.Name)
		if exists && prev.Kind != t.Kind {
			// The kind of a trigger cannot change: it is replaced.
			if err := c.DeleteWorkflowTrigger(ctx, ids[t.Name]); err != nil {
				return fmt.Errorf("replacing trigger %q: %w", t.Name, err)
			}
			exists = false
		}
		if !exists {
			body := map[string]any{"workflowId": workflowID, "name": t.Name, "kind": t.Kind, "rateLimitPerMinute": *t.RateLimitPerMinute}
			if t.Config != nil {
				config, err := TriggerConfigToAPI(t.Config)
				if err != nil {
					return fmt.Errorf("trigger %q: %w", t.Name, err)
				}
				body["config"] = config
			}
			if t.Secret != "" {
				body["secretName"] = t.Secret
			}
			if t.ResponseTimeoutSeconds != nil {
				body["responseTimeoutSeconds"] = *t.ResponseTimeoutSeconds
			}
			tok, err := c.CreateWorkflowTrigger(ctx, body)
			if err != nil {
				return fmt.Errorf("creating trigger %q: %w", t.Name, err)
			}
			res.Tokens = append(res.Tokens, CreatedTrigger{Workflow: workflow, Name: t.Name, Path: tok.Path, Token: tok.Token})
			if !*t.Enabled {
				if err := c.UpdateWorkflowTrigger(ctx, tok.ID, map[string]any{"isEnabled": false}); err != nil {
					return fmt.Errorf("disabling trigger %q: %w", t.Name, err)
				}
			}
			continue
		}
		if d := triggerChanges(prev, t); len(d) > 0 {
			delete(d, "kind")
			if config, ok := d["config"]; ok {
				converted, err := TriggerConfigToAPI(config)
				if err != nil {
					return fmt.Errorf("trigger %q: %w", t.Name, err)
				}
				d["config"] = converted
			}
			if err := c.UpdateWorkflowTrigger(ctx, ids[t.Name], d); err != nil {
				return fmt.Errorf("updating trigger %q: %w", t.Name, err)
			}
		}
	}
	for name := range current {
		if err := c.DeleteWorkflowTrigger(ctx, ids[name]); err != nil {
			return fmt.Errorf("deleting trigger %q: %w", name, err)
		}
	}
	return nil
}

// TriggerList returns the triggers, or none.
func (s WorkflowSpec) TriggerList() []WorkflowTriggerSpec {
	if s.Triggers == nil {
		return nil
	}
	return *s.Triggers
}

// Repointed is a workflow RepointJobs changed.
type Repointed struct {
	Name string
	// Steps are the keys of the steps that now run the new job.
	Steps []string
	// HasDraft is set when the workflow has a draft, which still runs the old job.
	HasDraft bool
}

// RepointJobs makes every step that runs one of the replaced jobs run its replacement. replaced maps old job ids
// to new ones. It changes only the job of those steps: steps keep their ids, keys and everything else, so their run
// history stays attached. It covers every workflow on the server, not only those in the files.
func RepointJobs(ctx context.Context, c *client.Client, replaced map[string]string, managedTag string) ([]Repointed, error) {
	newID := func(id string) (string, bool) {
		for old, n := range replaced {
			if strings.EqualFold(old, id) {
				return n, true
			}
		}
		return "", false
	}
	rows, err := c.ListWorkflows(ctx)
	if err != nil {
		return nil, fmt.Errorf("listing workflows: %w", err)
	}
	var out []Repointed
	for _, row := range rows {
		w, err := c.GetWorkflow(ctx, row.ID)
		if err != nil {
			return out, fmt.Errorf("reading workflow %q: %w", row.Name, err)
		}
		// The job of each step by the name the spec uses, after the replacement.
		nameToID := map[string]string{}
		var moved []string
		for _, st := range w.Steps {
			if st.JobID == nil {
				continue
			}
			id := *st.JobID
			if n, ok := newID(id); ok {
				id = n
				moved = append(moved, st.Key)
			}
			if prev, dup := nameToID[st.JobDisplayName]; dup && !strings.EqualFold(prev, id) {
				return out, fmt.Errorf("workflow %q runs two jobs named %q; rename one of them", w.Name, st.JobDisplayName)
			}
			nameToID[st.JobDisplayName] = id
		}
		if len(moved) == 0 {
			continue
		}
		cur, err := ReadWorkflow(ctx, c, row.ID, managedTag)
		if err != nil {
			return out, fmt.Errorf("reading workflow %q: %w", row.Name, err)
		}
		resolve := func(_ context.Context, name string) (string, error) {
			if id, ok := nameToID[name]; ok {
				return id, nil
			}
			return "", fmt.Errorf("no job named %q in workflow %q", name, w.Name)
		}
		steps, edges, err := graphBody(ctx, &cur.Spec.Spec, cur.StepIDs, resolve)
		if err != nil {
			return out, fmt.Errorf("workflow %q: %w", w.Name, err)
		}
		if err := c.UpdateWorkflow(ctx, row.ID, map[string]any{"steps": steps, "edges": edges}); err != nil {
			return out, fmt.Errorf("pointing workflow %q at the new job: %w", w.Name, err)
		}
		out = append(out, Repointed{Name: w.Name, Steps: moved, HasDraft: w.HasDraft()})
	}
	return out, nil
}
