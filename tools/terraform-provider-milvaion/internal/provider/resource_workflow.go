package provider

import (
	"bytes"
	"context"
	"fmt"
	"strings"

	"github.com/hashicorp/terraform-plugin-framework/path"
	"github.com/hashicorp/terraform-plugin-framework/resource"
	"github.com/hashicorp/terraform-plugin-framework/resource/schema"
	"github.com/hashicorp/terraform-plugin-framework/resource/schema/booldefault"
	"github.com/hashicorp/terraform-plugin-framework/resource/schema/planmodifier"
	"github.com/hashicorp/terraform-plugin-framework/resource/schema/stringplanmodifier"
	"github.com/hashicorp/terraform-plugin-framework/types"

	"github.com/Milvasoft/milvaion/tools/milvaion-cli/pkg/client"
	"github.com/Milvasoft/milvaion/tools/milvaion-cli/pkg/spec"
)

var (
	_ resource.Resource                   = (*workflowResource)(nil)
	_ resource.ResourceWithConfigure      = (*workflowResource)(nil)
	_ resource.ResourceWithImportState    = (*workflowResource)(nil)
	_ resource.ResourceWithValidateConfig = (*workflowResource)(nil)
)

// managedTag is the tag the provider puts on workflows, like the CLI, so a `milvaion apply --prune` with the
// default tag treats them as managed. Apply's conflict detection reads the fingerprint tag next to it.
const managedTag = "managed-by:milvaion-cli"

type workflowResource struct {
	client *client.Client
}

type workflowModel struct {
	ID            types.String `tfsdk:"id"`
	Name          types.String `tfsdk:"name"`
	Manifest      types.String `tfsdk:"manifest"`
	Force         types.Bool   `tfsdk:"force"`
	TriggerTokens types.Map    `tfsdk:"trigger_tokens"`
}

func newWorkflowResource() resource.Resource { return &workflowResource{} }

func (r *workflowResource) Metadata(_ context.Context, req resource.MetadataRequest, resp *resource.MetadataResponse) {
	resp.TypeName = req.ProviderTypeName + "_workflow"
}

func (r *workflowResource) Schema(_ context.Context, _ resource.SchemaRequest, resp *resource.SchemaResponse) {
	resp.Schema = schema.Schema{
		Description: "A Milvaion workflow, defined by the same milvaion/v1 `kind: Workflow` YAML the milvaion CLI applies " +
			"and exports. Steps reference jobs by display name, so one manifest works in every environment.",
		Attributes: map[string]schema.Attribute{
			"id": schema.StringAttribute{
				Computed:      true,
				Description:   "Workflow id.",
				PlanModifiers: []planmodifier.String{stringplanmodifier.UseStateForUnknown()},
			},
			"name": schema.StringAttribute{
				Computed:    true,
				Description: "metadata.name of the manifest.",
			},
			"manifest": schema.StringAttribute{
				Required: true,
				Description: "One `apiVersion: milvaion/v1`, `kind: Workflow` YAML document, e.g. file(\"workflows/etl.yaml\") or " +
					"the output of `milvaion export --kind workflow --name ...`. Step positions, notes and triggers it leaves out " +
					"stay as they are on the server.",
			},
			"force": schema.BoolAttribute{
				Optional: true, Computed: true, Default: booldefault.StaticBool(false),
				Description: "Overwrite the workflow even when it was changed outside Terraform since the last apply or has " +
					"unpublished draft edits (the draft is discarded). Defaults to false: such an apply fails.",
			},
			"trigger_tokens": schema.MapAttribute{
				Computed: true, Sensitive: true, ElementType: types.StringType,
				Description: "Tokens of the webhook triggers this resource created, by trigger name. The server shows a token " +
					"only once, so only triggers created by Terraform have one here.",
			},
		},
	}
}

func (r *workflowResource) Configure(_ context.Context, req resource.ConfigureRequest, resp *resource.ConfigureResponse) {
	if req.ProviderData == nil {
		return
	}
	c, ok := req.ProviderData.(*client.Client)
	if !ok {
		resp.Diagnostics.AddError("Unexpected provider data", fmt.Sprintf("expected *client.Client, got %T", req.ProviderData))
		return
	}
	r.client = c
}

func parseManifest(manifest string) (*spec.Workflow, error) {
	docs, err := spec.ParseDocuments(strings.NewReader(manifest), "manifest")
	if err != nil {
		return nil, err
	}
	if len(docs.Workflows) != 1 || len(docs.Jobs) != 0 {
		return nil, fmt.Errorf("manifest must hold exactly one kind: Workflow document; it holds %d workflow(s) and %d job(s)",
			len(docs.Workflows), len(docs.Jobs))
	}
	return &docs.Workflows[0], nil
}

func encodeManifest(w spec.Workflow) (string, error) {
	var buf bytes.Buffer
	if err := spec.EncodeDocuments(&buf, &spec.Documents{Workflows: []spec.Workflow{w}}); err != nil {
		return "", err
	}
	return buf.String(), nil
}

func (r *workflowResource) ValidateConfig(ctx context.Context, req resource.ValidateConfigRequest, resp *resource.ValidateConfigResponse) {
	var m workflowModel
	resp.Diagnostics.Append(req.Config.Get(ctx, &m)...)
	if resp.Diagnostics.HasError() || m.Manifest.IsUnknown() || m.Manifest.IsNull() {
		return
	}
	if _, err := parseManifest(m.Manifest.ValueString()); err != nil {
		resp.Diagnostics.AddAttributeError(path.Root("manifest"), "Invalid workflow manifest", err.Error())
	}
}

func tokensValue(tokens map[string]string) types.Map {
	elems := map[string]string{}
	for k, v := range tokens {
		elems[k] = v
	}
	m, _ := types.MapValueFrom(context.Background(), types.StringType, elems)
	return m
}

func (r *workflowResource) Create(ctx context.Context, req resource.CreateRequest, resp *resource.CreateResponse) {
	var plan workflowModel
	resp.Diagnostics.Append(req.Plan.Get(ctx, &plan)...)
	if resp.Diagnostics.HasError() {
		return
	}
	desired, err := parseManifest(plan.Manifest.ValueString())
	if err != nil {
		resp.Diagnostics.AddAttributeError(path.Root("manifest"), "Invalid workflow manifest", err.Error())
		return
	}
	rows, err := r.client.ListWorkflows(ctx)
	if err != nil {
		resp.Diagnostics.AddError("Listing workflows failed", err.Error())
		return
	}
	for _, row := range rows {
		if row.Name == desired.Name {
			resp.Diagnostics.AddError("Workflow already exists",
				fmt.Sprintf("a workflow named %q already exists (%s); import it with `terraform import` instead of creating a second one", desired.Name, row.ID))
			return
		}
	}
	step := spec.WorkflowStep{Action: spec.Create, Name: desired.Name, Desired: desired, Target: desired.Spec}
	res, err := spec.ApplyWorkflow(ctx, r.client, &step, managedTag, spec.JobResolverFor(r.client), false)
	if res != nil && res.ID != "" {
		// Save the id even when a later step failed, so the next apply does not create a duplicate.
		plan.ID = types.StringValue(res.ID)
	}
	plan.Name = types.StringValue(desired.Name)
	plan.TriggerTokens = tokensValue(createdTokens(res))
	if err != nil {
		resp.Diagnostics.AddError("Creating workflow failed", err.Error())
		if res != nil && res.ID != "" {
			resp.Diagnostics.Append(resp.State.Set(ctx, &plan)...)
		}
		return
	}
	warnNormalised(resp.Diagnostics.AddWarning, res)
	resp.Diagnostics.Append(resp.State.Set(ctx, &plan)...)
}

func createdTokens(res *spec.WorkflowResult) map[string]string {
	out := map[string]string{}
	if res != nil {
		for _, t := range res.Tokens {
			out[t.Name] = t.Token
		}
	}
	return out
}

func warnNormalised(add func(string, string), res *spec.WorkflowResult) {
	if res != nil && len(res.Normalised) > 0 {
		add("The server stored the workflow differently from the manifest",
			"The next plan will show these differences: "+strings.Join(res.Normalised, "; "))
	}
}

func (r *workflowResource) Read(ctx context.Context, req resource.ReadRequest, resp *resource.ReadResponse) {
	var state workflowModel
	resp.Diagnostics.Append(req.State.Get(ctx, &state)...)
	if resp.Diagnostics.HasError() {
		return
	}
	cur, err := spec.ReadWorkflow(ctx, r.client, state.ID.ValueString(), managedTag)
	if client.IsNotFound(err) {
		resp.State.RemoveResource(ctx)
		return
	}
	if err != nil {
		resp.Diagnostics.AddError("Reading workflow failed", err.Error())
		return
	}
	state.Name = types.StringValue(cur.Spec.Name)
	if state.Force.IsNull() {
		state.Force = types.BoolValue(false)
	}
	if state.TriggerTokens.IsNull() {
		state.TriggerTokens = tokensValue(nil)
	}
	var desired *spec.Workflow
	if !state.Manifest.IsNull() {
		desired, _ = parseManifest(state.Manifest.ValueString())
	}
	if desired == nil {
		// Imported: write what the server has.
		manifest, err := encodeManifest(cur.Spec)
		if err != nil {
			resp.Diagnostics.AddError("Encoding workflow failed", err.Error())
			return
		}
		state.Manifest = types.StringValue(manifest)
		resp.Diagnostics.Append(resp.State.Set(ctx, &state)...)
		return
	}
	step := spec.PlanWorkflow(desired, cur)
	if len(step.Changes) > 0 {
		// Drift: record the server's version of what the manifest manages, so the plan shows the difference.
		drifted := cur.Spec
		drifted.Spec = keepOnlyManaged(cur.Spec.Spec, &desired.Spec)
		manifest, err := encodeManifest(drifted)
		if err != nil {
			resp.Diagnostics.AddError("Encoding workflow failed", err.Error())
			return
		}
		state.Manifest = types.StringValue(manifest)
	}
	resp.Diagnostics.Append(resp.State.Set(ctx, &state)...)
}

// keepOnlyManaged drops from the server's spec what the manifest leaves to the server.
func keepOnlyManaged(server spec.WorkflowSpec, manifest *spec.WorkflowSpec) spec.WorkflowSpec {
	out := server
	if manifest.Notes == nil {
		out.Notes = nil
	}
	if manifest.Triggers == nil {
		out.Triggers = nil
	}
	positioned := map[string]bool{}
	for _, st := range manifest.Steps {
		positioned[st.Key] = st.Position != nil
	}
	out.Steps = append([]spec.WorkflowStepSpec(nil), server.Steps...)
	for i := range out.Steps {
		if !positioned[out.Steps[i].Key] {
			out.Steps[i].Position = nil
		}
	}
	return out
}

func (r *workflowResource) Update(ctx context.Context, req resource.UpdateRequest, resp *resource.UpdateResponse) {
	var plan, state workflowModel
	resp.Diagnostics.Append(req.Plan.Get(ctx, &plan)...)
	resp.Diagnostics.Append(req.State.Get(ctx, &state)...)
	if resp.Diagnostics.HasError() {
		return
	}
	desired, err := parseManifest(plan.Manifest.ValueString())
	if err != nil {
		resp.Diagnostics.AddAttributeError(path.Root("manifest"), "Invalid workflow manifest", err.Error())
		return
	}
	cur, err := spec.ReadWorkflow(ctx, r.client, state.ID.ValueString(), managedTag)
	if err != nil {
		resp.Diagnostics.AddError("Reading workflow failed", err.Error())
		return
	}
	step := spec.PlanWorkflow(desired, cur)
	force := plan.Force.ValueBool()
	if step.Conflict != "" && !force {
		resp.Diagnostics.AddError("Workflow changed outside Terraform",
			fmt.Sprintf("Refusing to update workflow %q: %s. Review the change, then set force = true to overwrite it.", desired.Name, step.Conflict))
		return
	}
	res, err := spec.ApplyWorkflow(ctx, r.client, &step, managedTag, spec.JobResolverFor(r.client), force)
	if err != nil {
		resp.Diagnostics.AddError("Updating workflow failed", err.Error())
		return
	}
	warnNormalised(resp.Diagnostics.AddWarning, res)
	// Keep the tokens of triggers that still exist, add the new ones.
	tokens := map[string]string{}
	if !state.TriggerTokens.IsNull() && !state.TriggerTokens.IsUnknown() {
		resp.Diagnostics.Append(state.TriggerTokens.ElementsAs(ctx, &tokens, false)...)
	}
	now, err := spec.ReadWorkflow(ctx, r.client, state.ID.ValueString(), managedTag)
	if err != nil {
		resp.Diagnostics.AddError("Reading the updated workflow failed", err.Error())
		return
	}
	for name := range tokens {
		if _, exists := now.TriggerIDs[name]; !exists {
			delete(tokens, name)
		}
	}
	for name, token := range createdTokens(res) {
		tokens[name] = token
	}
	plan.ID = state.ID
	plan.Name = types.StringValue(desired.Name)
	plan.TriggerTokens = tokensValue(tokens)
	resp.Diagnostics.Append(resp.State.Set(ctx, &plan)...)
}

func (r *workflowResource) Delete(ctx context.Context, req resource.DeleteRequest, resp *resource.DeleteResponse) {
	var state workflowModel
	resp.Diagnostics.Append(req.State.Get(ctx, &state)...)
	if resp.Diagnostics.HasError() {
		return
	}
	if _, err := r.client.GetWorkflow(ctx, state.ID.ValueString()); client.IsNotFound(err) {
		return
	}
	if err := r.client.DeleteWorkflow(ctx, state.ID.ValueString()); err != nil {
		resp.Diagnostics.AddError("Deleting workflow failed", err.Error())
	}
}

func (r *workflowResource) ImportState(ctx context.Context, req resource.ImportStateRequest, resp *resource.ImportStateResponse) {
	resource.ImportStatePassthroughID(ctx, path.Root("id"), req, resp)
}
