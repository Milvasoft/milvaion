package provider

import (
	"context"
	"strings"
	"testing"

	"github.com/hashicorp/terraform-plugin-framework/diag"
	"github.com/hashicorp/terraform-plugin-framework/resource"
	"github.com/hashicorp/terraform-plugin-framework/tfsdk"
	"github.com/hashicorp/terraform-plugin-framework/types"
	"github.com/hashicorp/terraform-plugin-go/tftypes"

	"github.com/Milvasoft/milvaion/tools/milvaion-cli/pkg/client"
	"github.com/Milvasoft/milvaion/tools/milvaion-cli/pkg/fakeapi"
)

// These tests call the job resource's methods directly, without a Terraform binary, the way Terraform calls them
// during a plan and an apply.

type jobHarness struct {
	t   *testing.T
	ctx context.Context
	r   *jobResource
	sch resource.SchemaResponse
	srv *fakeapi.Server
	c   *client.Client
}

func newJobHarness(t *testing.T) *jobHarness {
	srv := fakeapi.New()
	t.Cleanup(srv.Close)
	srv.Workers = append(srv.Workers, map[string]any{"workerId": "second-worker", "status": "Active", "jobNames": []string{"TestJob"}})
	c := client.New(srv.URL, fakeapi.APIKey)
	h := &jobHarness{t: t, ctx: context.Background(), r: &jobResource{client: c}, srv: srv, c: c}
	h.r.Schema(h.ctx, resource.SchemaRequest{}, &h.sch)
	return h
}

// config is a job as written in a configuration: every computed attribute that has no value yet is unknown.
func (h *jobHarness) config(name, worker, cron, executeAt string) jobModel {
	str := func(v string) types.String {
		if v == "" {
			return types.StringNull()
		}
		return types.StringValue(v)
	}
	return jobModel{
		ID: types.StringUnknown(), Name: types.StringValue(name), Description: types.StringNull(),
		Tags: types.SetNull(types.StringType), WorkerID: str(worker), JobName: types.StringValue("TestJob"),
		CronExpression: str(cron), ExecuteAt: str(executeAt), IsActive: types.BoolValue(true),
		ConcurrentExecutionPolicy: types.StringValue("Skip"), JobData: types.StringNull(),
		ZombieTimeoutMinutes: types.Int64Null(), ExecutionTimeoutSeconds: types.Int64Null(),
		AutoDisable: types.ObjectNull(autoDisableAttrTypes), IsExternal: types.BoolValue(false), ExternalJobID: types.StringNull(),
		TimeZone: types.StringUnknown(), MissedRunPolicy: types.StringUnknown(), MaxCatchUpRuns: types.Int64Unknown(),
	}
}

func (h *jobHarness) fatalIf(d diag.Diagnostics) {
	h.t.Helper()
	if d.HasError() {
		h.t.Fatal(d)
	}
}

func (h *jobHarness) plan(m jobModel) tfsdk.Plan {
	p := tfsdk.Plan{Schema: h.sch.Schema, Raw: tftypes.NewValue(h.sch.Schema.Type().TerraformType(h.ctx), nil)}
	h.fatalIf(p.Set(h.ctx, &m))
	return p
}

func (h *jobHarness) model(s tfsdk.State) jobModel {
	var m jobModel
	h.fatalIf(s.Get(h.ctx, &m))
	return m
}

func (h *jobHarness) create(m jobModel) tfsdk.State {
	resp := resource.CreateResponse{State: tfsdk.State{Schema: h.sch.Schema, Raw: tftypes.NewValue(h.sch.Schema.Type().TerraformType(h.ctx), nil)}}
	h.r.Create(h.ctx, resource.CreateRequest{Plan: h.plan(m)}, &resp)
	h.fatalIf(resp.Diagnostics)
	return resp.State
}

// apply plans m against the state the way Terraform does (the id is kept unless ModifyPlan says otherwise),
// then updates. It returns the new state and the plan's diagnostics.
func (h *jobHarness) apply(state tfsdk.State, m jobModel) (tfsdk.State, jobModel, diag.Diagnostics) {
	prior := h.model(state)
	m.ID = prior.ID // UseStateForUnknown
	if m.TimeZone.IsUnknown() {
		m.TimeZone = prior.TimeZone
	}
	if m.MissedRunPolicy.IsUnknown() {
		m.MissedRunPolicy = prior.MissedRunPolicy
	}
	if m.MaxCatchUpRuns.IsUnknown() {
		m.MaxCatchUpRuns = prior.MaxCatchUpRuns
	}
	planned := h.plan(m)
	mp := resource.ModifyPlanResponse{Plan: planned}
	h.r.ModifyPlan(h.ctx, resource.ModifyPlanRequest{State: state, Plan: planned}, &mp)
	h.fatalIf(mp.Diagnostics)
	var plannedModel jobModel
	h.fatalIf(mp.Plan.Get(h.ctx, &plannedModel))

	resp := resource.UpdateResponse{State: state}
	h.r.Update(h.ctx, resource.UpdateRequest{State: state, Plan: mp.Plan}, &resp)
	h.fatalIf(resp.Diagnostics)
	return resp.State, plannedModel, mp.Diagnostics
}

func TestJobReplaceKeepsWorkflowsOnTheJob(t *testing.T) {
	h := newJobHarness(t)
	state := h.create(h.config("tf-job", "test-worker", "0 0 * * * *", ""))
	oldID := h.model(state).ID.ValueString()

	// A workflow that runs the job, managed by Terraform too.
	wh := &workflowHarness{t: t, ctx: h.ctx, r: &workflowResource{client: h.c}, srv: h.srv}
	wh.r.Schema(h.ctx, resource.SchemaRequest{}, &wh.sch)
	wfState, wf := wh.create(workflowManifest)

	state, planned, warnings := h.apply(state, h.config("tf-job", "second-worker", "0 0 * * * *", ""))

	if !planned.ID.IsUnknown() {
		t.Fatalf("a worker change must plan a new id, plan kept %s", planned.ID.ValueString())
	}
	if warnings.WarningsCount() != 1 || !strings.Contains(warnings.Warnings()[0].Detail(), "worker_id") {
		t.Fatalf("want one plan warning naming worker_id, got %v", warnings)
	}
	newID := h.model(state).ID.ValueString()
	if newID == oldID || newID == "" {
		t.Fatalf("job was not replaced: %q -> %q", oldID, newID)
	}
	if _, exists := h.srv.Jobs[oldID]; exists {
		t.Fatal("the old job was not deleted")
	}
	if got := h.srv.Jobs[newID]["workerId"]; got != "second-worker" {
		t.Fatalf("new job runs on %v", got)
	}

	var stepJob any
	for _, st := range h.srv.Workflows[wf.ID.ValueString()]["steps"].([]map[string]any) {
		if st["key"] == "run" {
			stepJob = st["jobId"]
		}
	}
	if stepJob != newID {
		t.Fatalf("workflow step runs %v, want the new job %s", stepJob, newID)
	}

	// The workflow resource sees no drift and its next apply goes through without force.
	if got := wh.read(wfState); got.Manifest.ValueString() != workflowManifest {
		t.Fatalf("workflow shows drift after the job was replaced:\n%s", got.Manifest.ValueString())
	}
	if _, err := wh.update(wfState, workflowManifest, false); err != nil {
		t.Fatalf("workflow update after the job was replaced: %v", err)
	}
}

func TestJobReplaceWarnsAboutADraft(t *testing.T) {
	h := newJobHarness(t)
	state := h.create(h.config("tf-job", "test-worker", "0 0 * * * *", ""))
	wh := &workflowHarness{t: t, ctx: h.ctx, r: &workflowResource{client: h.c}, srv: h.srv}
	wh.r.Schema(h.ctx, resource.SchemaRequest{}, &wh.sch)
	_, wf := wh.create(workflowManifest)
	h.srv.SetDraft(wf.ID.ValueString())

	prior := h.model(state)
	m := h.config("tf-job", "second-worker", "0 0 * * * *", "")
	m.ID = types.StringUnknown()
	resp := resource.UpdateResponse{State: state}
	h.r.Update(h.ctx, resource.UpdateRequest{State: state, Plan: h.plan(m)}, &resp)
	h.fatalIf(resp.Diagnostics)
	if resp.Diagnostics.WarningsCount() != 1 || !strings.Contains(resp.Diagnostics.Warnings()[0].Detail(), "draft") {
		t.Fatalf("want a warning about the draft, got %v", resp.Diagnostics)
	}
	if h.model(resp.State).ID.ValueString() == prior.ID.ValueString() {
		t.Fatal("job was not replaced")
	}
}

func TestJobInPlaceChangesKeepTheID(t *testing.T) {
	h := newJobHarness(t)
	state := h.create(h.config("one-off", "test-worker", "", "2030-01-31T12:00:00+03:00"))
	id := h.model(state).ID.ValueString()

	// A new run time and a new name: the API changes both in place.
	state, planned, warnings := h.apply(state, h.config("one-off-renamed", "test-worker", "", "2031-02-01T08:30:00Z"))
	if planned.ID.ValueString() != id || len(warnings) != 0 {
		t.Fatalf("an in-place change planned id %v with %v", planned.ID, warnings)
	}
	got := h.model(state)
	if got.ID.ValueString() != id || len(h.srv.Jobs) != 1 {
		t.Fatalf("job was replaced: %s -> %s, %d jobs", id, got.ID.ValueString(), len(h.srv.Jobs))
	}
	job := h.srv.Jobs[id]
	if job["executeAt"] != "2031-02-01T08:30:00Z" || job["displayName"] != "one-off-renamed" {
		t.Fatalf("server job after update: executeAt=%v displayName=%v", job["executeAt"], job["displayName"])
	}
	if got.ExecuteAt.ValueString() != "2031-02-01T08:30:00Z" {
		t.Fatalf("state execute_at = %s", got.ExecuteAt.ValueString())
	}

	// The same instant written differently is not a change.
	changes, d := updateChanges(h.ctx, ptr(h.config("one-off-renamed", "test-worker", "", "2031-02-01T11:30:00+03:00")), &got)
	h.fatalIf(d)
	if _, sent := changes["executeAt"]; sent {
		t.Fatalf("an equal time was sent as a change: %v", changes)
	}
}

func TestReplacedBy(t *testing.T) {
	h := newJobHarness(t)
	base := h.config("x", "test-worker", "0 * * * * *", "")
	cases := map[string]struct {
		edit func(*jobModel)
		want string
	}{
		"nothing":           {func(*jobModel) {}, ""},
		"name only":         {func(m *jobModel) { m.Name = types.StringValue("y") }, ""},
		"worker":            {func(m *jobModel) { m.WorkerID = types.StringValue("second-worker") }, "worker_id"},
		"worker unknown":    {func(m *jobModel) { m.WorkerID = types.StringUnknown() }, "worker_id"},
		"external":          {func(m *jobModel) { m.IsExternal = types.BoolValue(true) }, "is_external"},
		"external id":       {func(m *jobModel) { m.ExternalJobID = types.StringValue("q1") }, "external_job_id"},
		"empty external id": {func(m *jobModel) { m.ExternalJobID = types.StringValue("") }, ""},
	}
	for name, tc := range cases {
		t.Run(name, func(t *testing.T) {
			plan := base
			tc.edit(&plan)
			if got := strings.Join(replacedBy(&plan, &base), ","); got != tc.want {
				t.Fatalf("replacedBy = %q, want %q", got, tc.want)
			}
		})
	}
}

func ptr[T any](v T) *T { return &v }

func TestJobTimeZoneAndMissedRunPolicy(t *testing.T) {
	h := newJobHarness(t)

	// Left out: the server's defaults are read back into state.
	state := h.create(h.config("tz-job", "test-worker", "0 0 2 * * *", ""))
	got := h.model(state)
	if got.TimeZone.ValueString() != "UTC" || got.MissedRunPolicy.ValueString() != "RunOnce" || got.MaxCatchUpRuns.ValueInt64() != 10 {
		t.Fatalf("defaults in state: %v %v %v", got.TimeZone, got.MissedRunPolicy, got.MaxCatchUpRuns)
	}
	id := got.ID.ValueString()

	// Set in the dashboard, still left out of the configuration: no change is sent.
	h.srv.Jobs[id]["timeZoneId"] = "Asia/Tokyo"
	refreshed := h.model(state)
	refreshed.TimeZone = types.StringValue("Asia/Tokyo")
	changes, d := updateChanges(h.ctx, ptr(func() jobModel {
		m := h.config("tz-job", "test-worker", "0 0 2 * * *", "")
		m.ID, m.TimeZone, m.MissedRunPolicy, m.MaxCatchUpRuns = refreshed.ID, refreshed.TimeZone, refreshed.MissedRunPolicy, refreshed.MaxCatchUpRuns
		return m
	}()), &refreshed)
	h.fatalIf(d)
	if len(changes) != 0 {
		t.Fatalf("an unmanaged time zone was sent: %v", changes)
	}

	// Set in the configuration: changed in place.
	m := h.config("tz-job", "test-worker", "0 0 2 * * *", "")
	m.TimeZone = types.StringValue("Europe/Istanbul")
	m.MissedRunPolicy = types.StringValue("RunAll")
	m.MaxCatchUpRuns = types.Int64Value(25)
	state, planned, warnings := h.apply(state, m)
	if planned.ID.ValueString() != id || len(warnings) != 0 {
		t.Fatalf("an in-place change planned id %v with %v", planned.ID, warnings)
	}
	job := h.srv.Jobs[id]
	if job["timeZoneId"] != "Europe/Istanbul" || job["missedRunPolicy"] != float64(2) || job["maxCatchUpRuns"] != float64(25) {
		t.Fatalf("server job: %v %v %v", job["timeZoneId"], job["missedRunPolicy"], job["maxCatchUpRuns"])
	}
	got = h.model(state)
	if got.TimeZone.ValueString() != "Europe/Istanbul" || got.MissedRunPolicy.ValueString() != "RunAll" || got.MaxCatchUpRuns.ValueInt64() != 25 {
		t.Fatalf("state: %v %v %v", got.TimeZone, got.MissedRunPolicy, got.MaxCatchUpRuns)
	}

	// Created with values.
	m = h.config("tz-new", "test-worker", "0 0 2 * * *", "")
	m.TimeZone = types.StringValue("America/New_York")
	m.MissedRunPolicy = types.StringValue("Skip")
	created := h.model(h.create(m))
	if j := h.srv.Jobs[created.ID.ValueString()]; j["timeZoneId"] != "America/New_York" || j["missedRunPolicy"] != float64(0) {
		t.Fatalf("created job: %v %v", j["timeZoneId"], j["missedRunPolicy"])
	}
}
