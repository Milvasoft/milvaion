package spec

import (
	"context"
	"encoding/json"
	"fmt"
	"io"
	"reflect"
	"sort"
	"strings"

	"github.com/Milvasoft/fulow/tools/fulow-cli/pkg/client"
)

// WorkflowCurrent is a workflow as it is on the server.
type WorkflowCurrent struct {
	ID   string
	Spec Workflow
	// Tags is the raw tag string, bookkeeping tags included.
	Tags     string
	HasDraft bool
	Managed  bool
	// Applied is the fingerprint the last apply recorded, or "".
	Applied string
	// StepIDs maps the keys of top-level steps to server step ids; BodyStepIDs does the same for the steps inside
	// bodies; TriggerIDs maps trigger names to ids.
	StepIDs     map[string]string
	BodyStepIDs map[string]string
	TriggerIDs  map[string]string
	// JobIDs maps the key of every step that runs a job, in a body or not, to the job's id.
	JobIDs map[string]string
}

// ReadWorkflow reads a workflow and its triggers from the server.
func ReadWorkflow(ctx context.Context, c *client.Client, id, managedTag string) (*WorkflowCurrent, error) {
	w, err := c.GetWorkflow(ctx, id)
	if err != nil {
		return nil, err
	}
	triggers, err := c.ListWorkflowTriggers(ctx, id)
	if err != nil {
		return nil, fmt.Errorf("reading the triggers of workflow %q: %w", w.Name, err)
	}
	if triggers == nil {
		triggers = []client.WorkflowTrigger{}
	}
	// The API names the jobs of top-level steps only; the jobs of steps inside bodies are looked up.
	bodySteps := apiBodySteps(w.Steps)
	var jobNames map[string]string
	known := map[string]bool{}
	for _, st := range w.Steps {
		if st.JobID != nil && st.JobDisplayName != "" {
			known[strings.ToLower(*st.JobID)] = true
		}
	}
	for _, st := range bodySteps {
		if st.JobID != nil && !known[strings.ToLower(*st.JobID)] {
			rows, err := c.ListJobs(ctx, "")
			if err != nil {
				return nil, fmt.Errorf("listing jobs for the steps inside the bodies of workflow %q: %w", w.Name, err)
			}
			jobNames = map[string]string{}
			for _, r := range rows {
				jobNames[r.ID] = r.DisplayName
			}
			break
		}
	}
	s, err := FromAPIWorkflowJobs(w, triggers, managedTag, jobNames)
	if err != nil {
		return nil, err
	}
	cur := &WorkflowCurrent{
		ID: w.ID, Spec: s, Tags: w.Tags, HasDraft: w.HasDraft(),
		Managed: ManagedTagOf(w.Tags, managedTag), Applied: Applied(w.Tags),
		StepIDs: map[string]string{}, BodyStepIDs: map[string]string{}, TriggerIDs: map[string]string{}, JobIDs: map[string]string{},
	}
	for _, st := range w.Steps {
		if st.Key != "" {
			cur.StepIDs[st.Key] = st.ID
			if st.JobID != nil {
				cur.JobIDs[st.Key] = *st.JobID
			}
		}
	}
	for _, st := range bodySteps {
		if st.Key != "" {
			cur.BodyStepIDs[st.Key] = st.ID
			if st.JobID != nil {
				cur.JobIDs[st.Key] = *st.JobID
			}
		}
	}
	// Steps without a key got one derived from their name; map those too, in the same order.
	byOrder := append([]client.WorkflowStep(nil), w.Steps...)
	sort.SliceStable(byOrder, func(i, j int) bool { return byOrder[i].Order < byOrder[j].Order })
	for i, st := range byOrder {
		if st.Key == "" && i < len(s.Spec.Steps) {
			cur.StepIDs[s.Spec.Steps[i].Key] = st.ID
			if st.JobID != nil {
				cur.JobIDs[s.Spec.Steps[i].Key] = *st.JobID
			}
		}
	}
	for _, t := range triggers {
		cur.TriggerIDs[t.Name] = t.ID
	}
	return cur, nil
}

// WorkflowStep is the plan for one workflow.
type WorkflowStep struct {
	Action Action
	Name   string
	ID     string
	// Desired is the workflow in the file; Target is what apply sends: Desired plus what the file leaves to the
	// server (positions, notes and triggers it does not set).
	Desired *Workflow
	Target  WorkflowSpec
	Current *WorkflowCurrent
	Changes []string
	// Conflict, when set, is why apply refuses to change the workflow without --force.
	Conflict string
	// RecordsFingerprint is set when only the bookkeeping tags change.
	RecordsFingerprint bool
}

// WorkflowPlan is the ordered list of workflow steps.
type WorkflowPlan struct {
	Steps []WorkflowStep
}

// HasChanges reports whether applying the plan would change anything.
func (p *WorkflowPlan) HasChanges() bool {
	for _, s := range p.Steps {
		if s.Action != NoChange {
			return true
		}
	}
	return false
}

// Count returns how many steps have the action.
func (p *WorkflowPlan) Count(a Action) int {
	n := 0
	for _, s := range p.Steps {
		if s.Action == a {
			n++
		}
	}
	return n
}

// Conflicts returns the steps apply refuses to run without --force.
func (p *WorkflowPlan) Conflicts() []WorkflowStep {
	var out []WorkflowStep
	for _, s := range p.Steps {
		if s.Conflict != "" {
			out = append(out, s)
		}
	}
	return out
}

// ComputeWorkflowPlan compares the desired workflows with the current ones (keyed by name). managed lists the
// workflows on the server that carry the managed tag; with prune, those not in desired are deleted.
func ComputeWorkflowPlan(desired []Workflow, current map[string]*WorkflowCurrent, managed []WorkflowCurrent, prune bool) WorkflowPlan {
	var plan WorkflowPlan
	inFile := map[string]bool{}
	for i := range desired {
		d := &desired[i]
		inFile[d.Name] = true
		cur := current[d.Name]
		if cur == nil {
			plan.Steps = append(plan.Steps, WorkflowStep{Action: Create, Name: d.Name, Desired: d, Target: d.Spec, Changes: DescribeNew(d.Spec)})
			continue
		}
		plan.Steps = append(plan.Steps, PlanWorkflow(d, cur))
	}
	if prune {
		var deletes []WorkflowStep
		for _, m := range managed {
			if !inFile[m.Spec.Name] {
				deletes = append(deletes, WorkflowStep{Action: Delete, Name: m.Spec.Name, ID: m.ID})
			}
		}
		sort.Slice(deletes, func(i, j int) bool { return deletes[i].Name < deletes[j].Name })
		plan.Steps = append(plan.Steps, deletes...)
	}
	return plan
}

// PlanWorkflow plans the change of one existing workflow to d.
func PlanWorkflow(d *Workflow, cur *WorkflowCurrent) WorkflowStep {
	target := d.Spec.KeepUnmanaged(&cur.Spec.Spec)
	step := WorkflowStep{Action: NoChange, Name: d.Name, ID: cur.ID, Desired: d, Target: target, Current: cur}
	step.Changes = DiffWorkflow(cur.Spec.Spec.Canonical(), target.Canonical())
	if cur.Spec.Name != d.Name {
		step.Changes = append([]string{fmt.Sprintf("name: %s -> %s", cur.Spec.Name, d.Name)}, step.Changes...)
	}
	switch {
	case len(step.Changes) > 0:
		step.Action = Update
		if cur.Applied == "" {
			step.Conflict = "it exists on the server, was not created by apply, and differs from the file"
		} else {
			step.Conflict = cur.Spec.Spec.ConflictWith(cur.Applied, &d.Spec)
		}
	case cur.Applied == "" || !cur.Managed:
		// Nothing to change, but the bookkeeping tags are missing or stale (an adopted workflow).
		step.Action = Update
		step.RecordsFingerprint = true
	}
	if cur.HasDraft && step.Action != NoChange {
		step.Conflict = "it has unpublished draft edits in the designer"
	}
	return step
}

// DescribeNew lists what creating a workflow sets.
func DescribeNew(s WorkflowSpec) []string {
	c := s.Canonical()
	var out []string
	if c.Schedule.Cron != "" {
		out = append(out, fmt.Sprintf("schedule: %s (%s)", c.Schedule.Cron, c.Schedule.TimeZone))
	}
	for _, st := range flattenSteps(c.Steps, "") {
		out = append(out, "+ step "+describeFlat(st))
	}
	for _, e := range c.Edges {
		out = append(out, "+ edge "+describeEdge(e))
	}
	for _, st := range flattenSteps(c.Steps, "") {
		for _, e := range bodyEdges(c.Steps, st.Key) {
			out = append(out, fmt.Sprintf("+ edge %s (in %s)", describeEdge(e), st.Key))
		}
	}
	if c.Triggers != nil {
		for _, t := range *c.Triggers {
			out = append(out, "+ trigger "+t.Name)
		}
	}
	return out
}

func describeStep(st WorkflowStepSpec) string {
	s := fmt.Sprintf("%s (%s", st.Key, st.Type)
	if st.Job != "" {
		s += ", job " + st.Job
	}
	return s + ")"
}

func describeFlat(st flatStep) string {
	s := describeStep(st.WorkflowStepSpec)
	if st.Parent != "" {
		s += " in " + st.Parent
	}
	return s
}

// bodyEdges returns the edges of the body of the step with the key, at any depth.
func bodyEdges(steps []WorkflowStepSpec, key string) []WorkflowEdgeSpec {
	for _, st := range steps {
		if st.Body == nil {
			continue
		}
		if st.Key == key {
			return st.Body.Edges
		}
		if e := bodyEdges(st.Body.Steps, key); e != nil {
			return e
		}
	}
	return nil
}

func describeEdge(e WorkflowEdgeSpec) string {
	s := e.From
	if e.FromPort != "" {
		s += "." + e.FromPort
	}
	s += " -> " + e.To
	if e.ToPort != "" {
		s += "." + e.ToPort
	}
	if e.Label != "" {
		s += fmt.Sprintf(" [%s]", e.Label)
	}
	return s
}

// DiffWorkflow describes how two canonical specs differ, one line per change.
func DiffWorkflow(old, new WorkflowSpec) []string {
	var out []string
	field := func(name string, a, b any) {
		if !reflect.DeepEqual(a, b) {
			out = append(out, fmt.Sprintf("%s: %s -> %s", name, short(a), short(b)))
		}
	}
	field("description", old.Description, new.Description)
	field("tags", old.Tags, new.Tags)
	field("active", *old.Active, *new.Active)
	field("failureStrategy", old.FailureStrategy, new.FailureStrategy)
	field("maxStepRetries", *old.MaxStepRetries, *new.MaxStepRetries)
	field("maxRetryAfter", *old.MaxRetryAfter, *new.MaxRetryAfter)
	field("timeoutSeconds", old.TimeoutSeconds, new.TimeoutSeconds)
	field("exposeAsTool", *old.ExposeAsTool, *new.ExposeAsTool)
	field("schedule.cron", old.Schedule.Cron, new.Schedule.Cron)
	field("schedule.timeZone", old.Schedule.TimeZone, new.Schedule.TimeZone)
	field("schedule.overlapPolicy", old.Schedule.OverlapPolicy, new.Schedule.OverlapPolicy)
	field("schedule.maxConcurrentRuns", old.Schedule.MaxConcurrentRuns, new.Schedule.MaxConcurrentRuns)
	field("schedule.concurrencyKey", old.Schedule.ConcurrencyKey, new.Schedule.ConcurrencyKey)
	field("schedule.concurrencyGroup", old.Schedule.ConcurrencyGroup, new.Schedule.ConcurrencyGroup)
	field("schedule.deadlineSeconds", old.Schedule.DeadlineSeconds, new.Schedule.DeadlineSeconds)
	field("schedule.input", old.Schedule.Input, new.Schedule.Input)
	field("inputSchema", old.InputSchema, new.InputSchema)
	field("notes", old.Notes, new.Notes)

	oldFlat, newFlat := flattenSteps(old.Steps, ""), flattenSteps(new.Steps, "")
	oldSteps := map[string]flatStep{}
	for _, st := range oldFlat {
		oldSteps[st.Key] = st
	}
	newKeys := map[string]bool{}
	for _, st := range newFlat {
		newKeys[st.Key] = true
		prev, ok := oldSteps[st.Key]
		if !ok {
			out = append(out, "+ step "+describeFlat(st))
			continue
		}
		var parts []string
		cmp := func(name string, a, b any) {
			if !reflect.DeepEqual(a, b) {
				parts = append(parts, fmt.Sprintf("%s %s -> %s", name, short(a), short(b)))
			}
		}
		cmp("name", prev.Name, st.Name)
		cmp("type", prev.Type, st.Type)
		cmp("job", prev.Job, st.Job)
		cmp("config", prev.Config, st.Config)
		cmp("input", prev.Input, st.Input)
		cmp("policy", prev.Policy, st.Policy)
		cmp("delaySeconds", prev.DelaySeconds, st.DelaySeconds)
		cmp("disabled", prev.Disabled, st.Disabled)
		cmp("in", prev.Parent, st.Parent)
		cmp("body edges", bodyEdges(old.Steps, st.Key), bodyEdges(new.Steps, st.Key))
		cmp("position", prev.Position, st.Position)
		if len(parts) > 0 {
			out = append(out, fmt.Sprintf("~ step %s: %s", st.Key, strings.Join(parts, "; ")))
		}
	}
	for _, st := range oldFlat {
		if !newKeys[st.Key] {
			out = append(out, "- step "+describeFlat(st))
		}
	}
	if !sameOrder(old.Steps, new.Steps) {
		keys := make([]string, len(new.Steps))
		for i, st := range new.Steps {
			keys[i] = st.Key
		}
		out = append(out, "step order: "+strings.Join(keys, ", "))
	}

	oldEdges := map[string]WorkflowEdgeSpec{}
	for _, e := range old.Edges {
		oldEdges[edgeID(e)] = e
	}
	newEdges := map[string]bool{}
	for _, e := range new.Edges {
		id := edgeID(e)
		newEdges[id] = true
		prev, ok := oldEdges[id]
		if !ok {
			out = append(out, "+ edge "+describeEdge(e))
		} else if !reflect.DeepEqual(prev, e) {
			out = append(out, fmt.Sprintf("~ edge %s: label %s -> %s, config %s -> %s", describeEdge(e), short(prev.Label), short(e.Label), short(prev.Config), short(e.Config)))
		}
	}
	for _, e := range old.Edges {
		if !newEdges[edgeID(e)] {
			out = append(out, "- edge "+describeEdge(e))
		}
	}

	if new.Triggers != nil {
		oldTriggers := map[string]WorkflowTriggerSpec{}
		if old.Triggers != nil {
			for _, t := range *old.Triggers {
				oldTriggers[t.Name] = t
			}
		}
		for _, t := range *new.Triggers {
			prev, ok := oldTriggers[t.Name]
			if !ok {
				out = append(out, "+ trigger "+t.Name)
				continue
			}
			if d := triggerChanges(prev, t); len(d) > 0 {
				var parts []string
				for k, v := range d {
					parts = append(parts, fmt.Sprintf("%s -> %s", k, short(v)))
				}
				sort.Strings(parts)
				out = append(out, fmt.Sprintf("~ trigger %s: %s", t.Name, strings.Join(parts, "; ")))
			}
			delete(oldTriggers, t.Name)
		}
		var gone []string
		for name := range oldTriggers {
			gone = append(gone, name)
		}
		sort.Strings(gone)
		for _, name := range gone {
			out = append(out, "- trigger "+name)
		}
	}
	return out
}

func sameOrder(a, b []WorkflowStepSpec) bool {
	in := map[string]bool{}
	for _, st := range b {
		in[st.Key] = true
	}
	var x, y []string
	for _, st := range a {
		if in[st.Key] {
			x = append(x, st.Key)
		}
	}
	inA := map[string]bool{}
	for _, st := range a {
		inA[st.Key] = true
	}
	for _, st := range b {
		if inA[st.Key] {
			y = append(y, st.Key)
		}
	}
	return reflect.DeepEqual(x, y)
}

// triggerChanges returns the UpdateWorkflowTriggerCommand properties that differ, both canonical.
func triggerChanges(old, new WorkflowTriggerSpec) map[string]any {
	out := map[string]any{}
	if *old.Enabled != *new.Enabled {
		out["isEnabled"] = *new.Enabled
	}
	if old.Secret != new.Secret {
		out["secretName"] = new.Secret
	}
	if !reflect.DeepEqual(old.ResponseTimeoutSeconds, new.ResponseTimeoutSeconds) {
		out["responseTimeoutSeconds"] = new.ResponseTimeoutSeconds
	}
	if *old.RateLimitPerMinute != *new.RateLimitPerMinute {
		out["rateLimitPerMinute"] = *new.RateLimitPerMinute
	}
	if old.Kind != new.Kind {
		out["kind"] = new.Kind
	}
	if !reflect.DeepEqual(old.Config, new.Config) {
		out["config"] = new.Config
	}
	return out
}

func short(v any) string {
	switch t := v.(type) {
	case nil:
		return "(none)"
	case string:
		if t == "" {
			return `""`
		}
		return t
	case *int:
		if t == nil {
			return "(none)"
		}
		return fmt.Sprint(*t)
	case *Position:
		if t == nil {
			return "(none)"
		}
		return fmt.Sprintf("(%g, %g)", t.X, t.Y)
	case []string:
		if len(t) == 0 {
			return "[]"
		}
		return "[" + strings.Join(t, ", ") + "]"
	}
	b, err := json.Marshal(v)
	if err != nil {
		return fmt.Sprint(v)
	}
	s := string(b)
	if len(s) > 80 {
		s = s[:77] + "..."
	}
	return s
}

// Print writes a human readable plan.
func (p *WorkflowPlan) Print(w io.Writer, verbose bool) {
	for _, s := range p.Steps {
		if s.Action == NoChange && !verbose {
			continue
		}
		label := "workflow " + s.Name
		if s.ID != "" {
			label += " (" + s.ID + ")"
		}
		fmt.Fprintf(w, "%s %s %s\n", s.Action.symbol(), s.Action, label)
		for _, c := range s.Changes {
			fmt.Fprintf(w, "      %s\n", c)
		}
		if s.RecordsFingerprint {
			fmt.Fprintf(w, "      (records the managed tag and the applied fingerprint)\n")
		}
		if s.Conflict != "" {
			fmt.Fprintf(w, "      ! conflict: %s\n", s.Conflict)
		}
	}
}
