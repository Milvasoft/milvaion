package provider

import (
	"context"
	"fmt"
	"os"
	"strings"
	"testing"
	"time"

	"github.com/hashicorp/terraform-plugin-framework/path"
	"github.com/hashicorp/terraform-plugin-framework/resource"
	"github.com/hashicorp/terraform-plugin-framework/tfsdk"
	"github.com/hashicorp/terraform-plugin-framework/types"
	"github.com/hashicorp/terraform-plugin-go/tftypes"

	"github.com/Milvasoft/milvaion/tools/milvaion-cli/pkg/client"
	"github.com/Milvasoft/milvaion/tools/milvaion-cli/pkg/fakeapi"
)

// These tests call the workflow resource's CRUD methods directly, without a Terraform binary.

const workflowManifest = `apiVersion: milvaion/v1
kind: Workflow
metadata: {name: tf-etl}
spec:
  description: from terraform
  steps:
    - {key: run, job: tf-job}
    - {key: pause, type: Delay, config: {seconds: 5}}
  edges:
    - {from: run, to: pause}
  triggers:
    - {name: hook}
`

type workflowHarness struct {
	t   *testing.T
	ctx context.Context
	r   *workflowResource
	sch resource.SchemaResponse
	srv *fakeapi.Server
}

func newWorkflowHarness(t *testing.T) *workflowHarness {
	srv := fakeapi.New()
	t.Cleanup(srv.Close)
	srv.Jobs["00000000-0000-0000-0000-00000000f001"] = map[string]any{"id": "00000000-0000-0000-0000-00000000f001", "displayName": "tf-job"}
	h := &workflowHarness{t: t, ctx: context.Background(), r: &workflowResource{client: client.New(srv.URL, fakeapi.APIKey)}, srv: srv}
	h.r.Schema(h.ctx, resource.SchemaRequest{}, &h.sch)
	return h
}

func (h *workflowHarness) emptyState() tfsdk.State {
	return tfsdk.State{Schema: h.sch.Schema, Raw: tftypes.NewValue(h.sch.Schema.Type().TerraformType(h.ctx), nil)}
}

func (h *workflowHarness) plan(m workflowModel) tfsdk.Plan {
	p := tfsdk.Plan{Schema: h.sch.Schema, Raw: tftypes.NewValue(h.sch.Schema.Type().TerraformType(h.ctx), nil)}
	if d := p.Set(h.ctx, &m); d.HasError() {
		h.t.Fatal(d)
	}
	return p
}

func (h *workflowHarness) model(s tfsdk.State) workflowModel {
	var m workflowModel
	if d := s.Get(h.ctx, &m); d.HasError() {
		h.t.Fatal(d)
	}
	return m
}

func (h *workflowHarness) create(manifest string) (tfsdk.State, workflowModel) {
	resp := resource.CreateResponse{State: h.emptyState()}
	h.r.Create(h.ctx, resource.CreateRequest{Plan: h.plan(workflowModel{
		ID: types.StringUnknown(), Name: types.StringUnknown(), Manifest: types.StringValue(manifest),
		Force: types.BoolValue(false), TriggerTokens: types.MapUnknown(types.StringType),
	})}, &resp)
	if resp.Diagnostics.HasError() {
		h.t.Fatalf("create: %v", resp.Diagnostics)
	}
	return resp.State, h.model(resp.State)
}

func (h *workflowHarness) read(s tfsdk.State) workflowModel {
	resp := resource.ReadResponse{State: s}
	h.r.Read(h.ctx, resource.ReadRequest{State: s}, &resp)
	if resp.Diagnostics.HasError() {
		h.t.Fatalf("read: %v", resp.Diagnostics)
	}
	return h.model(resp.State)
}

func (h *workflowHarness) update(s tfsdk.State, manifest string, force bool) (tfsdk.State, error) {
	prior := h.model(s)
	resp := resource.UpdateResponse{State: s}
	h.r.Update(h.ctx, resource.UpdateRequest{State: s, Plan: h.plan(workflowModel{
		ID: prior.ID, Name: types.StringUnknown(), Manifest: types.StringValue(manifest),
		Force: types.BoolValue(force), TriggerTokens: types.MapUnknown(types.StringType),
	})}, &resp)
	if resp.Diagnostics.HasError() {
		return s, errorf(resp.Diagnostics.Errors()[0].Detail())
	}
	return resp.State, nil
}

type errorf string

func (e errorf) Error() string { return string(e) }

func TestWorkflowResourceLifecycleWithoutTerraform(t *testing.T) {
	h := newWorkflowHarness(t)
	state, m := h.create(workflowManifest)
	if m.ID.ValueString() == "" || m.Name.ValueString() != "tf-etl" {
		t.Fatalf("state after create: %+v", m)
	}
	tokens := map[string]string{}
	m.TriggerTokens.ElementsAs(h.ctx, &tokens, false)
	if !strings.HasPrefix(tokens["hook"], "secret-token-") {
		t.Fatalf("trigger token not kept in state: %v", tokens)
	}
	wf := h.srv.Workflows[m.ID.ValueString()]
	if !strings.Contains(wf["tags"].(string), "milvaion-applied:") {
		t.Fatalf("no fingerprint tag: %v", wf["tags"])
	}

	// No drift: Read keeps the manifest as written.
	if got := h.read(state); got.Manifest.ValueString() != workflowManifest {
		t.Fatalf("read changed the manifest without drift:\n%s", got.Manifest.ValueString())
	}

	// Update in place.
	changed := strings.Replace(workflowManifest, "seconds: 5", "seconds: 9", 1)
	state, err := h.update(state, changed, false)
	if err != nil {
		t.Fatal(err)
	}
	if got := h.read(state); got.Manifest.ValueString() != changed {
		t.Fatalf("read after update shows drift:\n%s", got.Manifest.ValueString())
	}
	tokens = map[string]string{}
	h.model(state).TriggerTokens.ElementsAs(h.ctx, &tokens, false)
	if tokens["hook"] == "" {
		t.Fatal("update lost the token of a trigger that still exists")
	}

	// Somebody edits it in the dashboard: Read shows the drift, and Update refuses without force.
	h.srv.EditWorkflow(m.ID.ValueString(), "description", "edited by hand")
	drift := h.read(state)
	if !strings.Contains(drift.Manifest.ValueString(), "edited by hand") {
		t.Fatalf("drift not visible in state:\n%s", drift.Manifest.ValueString())
	}
	if _, err := h.update(state, changed, false); err == nil || !strings.Contains(err.Error(), "changed on the server") {
		t.Fatalf("want a conflict, got %v", err)
	}
	if _, err := h.update(state, changed, true); err != nil {
		t.Fatalf("force: %v", err)
	}
	if wf["description"] != "from terraform" {
		t.Fatalf("force did not overwrite: %v", wf["description"])
	}

	// Import reads the whole workflow back as a manifest.
	imported := h.emptyState()
	if d := imported.SetAttribute(h.ctx, pathRoot("id"), m.ID.ValueString()); d.HasError() {
		t.Fatal(d)
	}
	got := h.read(imported)
	if !strings.Contains(got.Manifest.ValueString(), "kind: Workflow") || !strings.Contains(got.Manifest.ValueString(), "job: tf-job") {
		t.Fatalf("import manifest:\n%s", got.Manifest.ValueString())
	}

	resp := resource.DeleteResponse{}
	h.r.Delete(h.ctx, resource.DeleteRequest{State: state}, &resp)
	if resp.Diagnostics.HasError() || len(h.srv.Workflows) != 0 {
		t.Fatalf("delete: %v", resp.Diagnostics)
	}
}

func TestWorkflowResourceRefusesADuplicateName(t *testing.T) {
	h := newWorkflowHarness(t)
	h.create(workflowManifest)
	resp := resource.CreateResponse{State: h.emptyState()}
	h.r.Create(h.ctx, resource.CreateRequest{Plan: h.plan(workflowModel{
		ID: types.StringUnknown(), Name: types.StringUnknown(), Manifest: types.StringValue(workflowManifest),
		Force: types.BoolValue(false), TriggerTokens: types.MapUnknown(types.StringType),
	})}, &resp)
	if !resp.Diagnostics.HasError() || !strings.Contains(resp.Diagnostics.Errors()[0].Detail(), "import it") {
		t.Fatalf("want a duplicate-name error, got %v", resp.Diagnostics)
	}
}

func TestWorkflowManifestValidation(t *testing.T) {
	for _, bad := range []string{
		"apiVersion: milvaion/v1\nkind: Job\nmetadata: {name: j}\nspec: {cron: \"0 * * * * *\", worker: w, jobName: J}\n",
		strings.Replace(workflowManifest, "to: pause", "to: nowhere", 1),
	} {
		if _, err := parseManifest(bad); err == nil {
			t.Errorf("no error for:\n%s", bad)
		}
	}
}

func pathRoot(name string) path.Path { return path.Root(name) }

// TestWorkflowResourceRealAPI runs the resource's CRUD methods against a real Milvaion, without a Terraform binary.
// It is skipped unless MILVAION_E2E=1 and MILVAION_ACC_URL, MILVAION_ACC_API_KEY, MILVAION_ACC_WORKER_ID and
// MILVAION_ACC_JOB_NAME are set. The key also needs WorkflowManagement.* (Trigger included).
func TestWorkflowResourceRealAPI(t *testing.T) {
	url, key := os.Getenv("MILVAION_ACC_URL"), os.Getenv("MILVAION_ACC_API_KEY")
	worker, jobName := os.Getenv("MILVAION_ACC_WORKER_ID"), os.Getenv("MILVAION_ACC_JOB_NAME")
	if os.Getenv("MILVAION_E2E") == "" || url == "" || key == "" || worker == "" || jobName == "" {
		t.Skip("set MILVAION_E2E=1, MILVAION_ACC_URL, MILVAION_ACC_API_KEY, MILVAION_ACC_WORKER_ID and MILVAION_ACC_JOB_NAME")
	}
	ctx := context.Background()
	c := client.New(url, key)
	suffix := fmt.Sprint(time.Now().UnixNano())
	job := "tf-acc-wf-job-" + suffix
	jobID, err := c.CreateJob(ctx, map[string]any{"displayName": job, "workerId": worker, "selectedJobName": jobName,
		"cronExpression": "0 0 0 1 1 *", "isActive": false, "tags": "tf-acc"})
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = c.DeleteJob(ctx, jobID) })

	h := &workflowHarness{t: t, ctx: ctx, r: &workflowResource{client: c}}
	h.r.Schema(ctx, resource.SchemaRequest{}, &h.sch)
	manifest := strings.NewReplacer("tf-etl", "tf-acc-wf-"+suffix, "tf-job", job).Replace(workflowManifest)
	state, m := h.create(manifest)
	t.Cleanup(func() { _ = c.DeleteWorkflow(ctx, m.ID.ValueString()) })
	tokens := map[string]string{}
	m.TriggerTokens.ElementsAs(ctx, &tokens, false)
	if tokens["hook"] == "" {
		t.Fatal("no token for the new trigger")
	}
	if got := h.read(state); got.Manifest.ValueString() != manifest {
		t.Fatalf("drift right after create:\n%s", got.Manifest.ValueString())
	}
	changed := strings.Replace(manifest, "seconds: 5", "seconds: 9", 1)
	if state, err = h.update(state, changed, false); err != nil {
		t.Fatal(err)
	}
	if got := h.read(state); got.Manifest.ValueString() != changed {
		t.Fatalf("drift after update:\n%s", got.Manifest.ValueString())
	}
	if err := c.UpdateWorkflow(ctx, m.ID.ValueString(), map[string]any{"description": "edited by hand"}); err != nil {
		t.Fatal(err)
	}
	if got := h.read(state); !strings.Contains(got.Manifest.ValueString(), "edited by hand") {
		t.Fatalf("drift not shown:\n%s", got.Manifest.ValueString())
	}
	if _, err := h.update(state, changed, false); err == nil {
		t.Fatal("an update over a change made outside Terraform went through without force")
	}
	if state, err = h.update(state, changed, true); err != nil {
		t.Fatalf("force: %v", err)
	}
	if got := h.read(state); got.Manifest.ValueString() != changed {
		t.Fatalf("drift after force:\n%s", got.Manifest.ValueString())
	}
	resp := resource.DeleteResponse{}
	h.r.Delete(ctx, resource.DeleteRequest{State: state}, &resp)
	if resp.Diagnostics.HasError() {
		t.Fatal(resp.Diagnostics)
	}
	if _, err := c.GetWorkflow(ctx, m.ID.ValueString()); !client.IsNotFound(err) {
		t.Fatalf("workflow still there after delete: %v", err)
	}
}
