package provider

import (
	"context"
	"fmt"
	"strings"

	"github.com/hashicorp/terraform-plugin-framework-validators/int64validator"
	"github.com/hashicorp/terraform-plugin-framework-validators/stringvalidator"
	"github.com/hashicorp/terraform-plugin-framework/path"
	"github.com/hashicorp/terraform-plugin-framework/resource"
	"github.com/hashicorp/terraform-plugin-framework/resource/schema"
	"github.com/hashicorp/terraform-plugin-framework/resource/schema/booldefault"
	"github.com/hashicorp/terraform-plugin-framework/resource/schema/int64planmodifier"
	"github.com/hashicorp/terraform-plugin-framework/resource/schema/planmodifier"
	"github.com/hashicorp/terraform-plugin-framework/resource/schema/stringdefault"
	"github.com/hashicorp/terraform-plugin-framework/resource/schema/stringplanmodifier"
	"github.com/hashicorp/terraform-plugin-framework/schema/validator"
	"github.com/hashicorp/terraform-plugin-framework/types"

	"github.com/Milvasoft/milvaion/tools/milvaion-cli/pkg/client"
	"github.com/Milvasoft/milvaion/tools/milvaion-cli/pkg/spec"
)

var (
	_ resource.Resource                   = (*jobResource)(nil)
	_ resource.ResourceWithConfigure      = (*jobResource)(nil)
	_ resource.ResourceWithImportState    = (*jobResource)(nil)
	_ resource.ResourceWithValidateConfig = (*jobResource)(nil)
	_ resource.ResourceWithModifyPlan     = (*jobResource)(nil)
)

// replacementNote is how a replacement is described in the schema and in the plan warning.
const replacementNote = "Changing it replaces the job: apply creates a new job, points the workflow steps that run the old " +
	"job at the new one, then deletes the old job."

type jobResource struct {
	client *client.Client
}

func newJobResource() resource.Resource { return &jobResource{} }

func (r *jobResource) Metadata(_ context.Context, req resource.MetadataRequest, resp *resource.MetadataResponse) {
	resp.TypeName = req.ProviderTypeName + "_job"
}

func (r *jobResource) Schema(_ context.Context, _ resource.SchemaRequest, resp *resource.SchemaResponse) {
	resp.Schema = schema.Schema{
		Description: "A Milvaion scheduled job.",
		Attributes: map[string]schema.Attribute{
			"id": schema.StringAttribute{
				Computed:      true,
				Description:   "Job id.",
				PlanModifiers: []planmodifier.String{stringplanmodifier.UseStateForUnknown()},
			},
			"name": schema.StringAttribute{
				Required:    true,
				Description: "Display name.",
				Validators:  []validator.String{stringvalidator.LengthAtLeast(1)},
			},
			"description": schema.StringAttribute{Optional: true, Description: "Free text shown in the dashboard."},
			"tags": schema.SetAttribute{
				Optional: true, ElementType: types.StringType,
				Description: "Tags. They must not contain commas.",
				Validators:  nil,
			},
			"worker_id": schema.StringAttribute{
				Optional:    true,
				Description: "Worker that runs the job. " + replacementNote,
			},
			"job_name": schema.StringAttribute{Optional: true, Description: "Job type on the worker, e.g. SendEmailJob."},
			"cron_expression": schema.StringAttribute{
				Optional:    true,
				Description: "Six-field cron expression, seconds first: \"0 0 2 * * *\" runs at 02:00 every day.",
			},
			"execute_at": schema.StringAttribute{
				Optional:    true,
				Description: "RFC 3339 time of a one-time run, in the future. Ignored when cron_expression is set. Changed in place.",
			},
			"is_active": schema.BoolAttribute{
				Optional: true, Computed: true, Default: booldefault.StaticBool(true),
				Description: "Whether the scheduler dispatches the job. Defaults to true.",
			},
			"concurrent_execution_policy": schema.StringAttribute{
				Optional: true, Computed: true, Default: stringdefault.StaticString("Skip"),
				Description: "What happens when a run is due while the previous one is still running: Skip or Queue. Defaults to Skip.",
				Validators:  []validator.String{stringvalidator.OneOf(client.ConcurrencyPolicies...)},
			},
			"time_zone": schema.StringAttribute{
				Optional: true, Computed: true,
				Description:   "IANA time zone the cron expression runs in, e.g. Europe/Istanbul. Leave it out to keep the server's zone (UTC for a new job).",
				PlanModifiers: []planmodifier.String{stringplanmodifier.UseStateForUnknown()},
				Validators:    []validator.String{stringvalidator.LengthAtLeast(1)},
			},
			"missed_run_policy": schema.StringAttribute{
				Optional: true, Computed: true,
				Description:   "What happens to runs missed while the scheduler was down: Skip, RunOnce or RunAll. Leave it out to keep the server's policy (RunOnce for a new job).",
				PlanModifiers: []planmodifier.String{stringplanmodifier.UseStateForUnknown()},
				Validators:    []validator.String{stringvalidator.OneOf(client.MissedRunPolicies...)},
			},
			"max_catch_up_runs": schema.Int64Attribute{
				Optional: true, Computed: true,
				Description:   "With missed_run_policy RunAll, the most missed runs that are run (1 to 100). Leave it out to keep the server's value (10 for a new job).",
				PlanModifiers: []planmodifier.Int64{int64planmodifier.UseStateForUnknown()},
				Validators:    []validator.Int64{int64validator.Between(1, 100)},
			},
			"job_data": schema.StringAttribute{
				Optional:    true,
				Description: "JSON payload passed to the job. Use jsonencode({...}).",
			},
			"zombie_timeout_minutes": schema.Int64Attribute{
				Optional: true, Description: "Minutes a run may stay queued before it is marked failed. Unset uses the server default.",
				Validators: []validator.Int64{int64validator.AtLeast(1)},
			},
			"execution_timeout_seconds": schema.Int64Attribute{
				Optional: true, Description: "Seconds a run may take before the worker cancels it. Unset uses the worker default.",
				Validators: []validator.Int64{int64validator.AtLeast(1)},
			},
			"auto_disable": schema.SingleNestedAttribute{
				Optional:    true,
				Description: "Switch the job off after repeated failures. Leave it out to keep whatever the server has.",
				Attributes: map[string]schema.Attribute{
					"enabled": schema.BoolAttribute{
						Optional: true, Computed: true, Default: booldefault.StaticBool(true),
						Description: "Defaults to true.",
					},
					"threshold": schema.Int64Attribute{
						Optional: true, Description: "Failures in the window that disable the job. Unset uses the server default.",
						Validators: []validator.Int64{int64validator.AtLeast(1)},
					},
					"failure_window_minutes": schema.Int64Attribute{
						Optional: true, Description: "Window the failures are counted in. Unset uses the server default.",
						Validators: []validator.Int64{int64validator.AtLeast(1)},
					},
				},
			},
			"is_external": schema.BoolAttribute{
				Optional: true, Computed: true, Default: booldefault.StaticBool(false),
				Description: "The job runs in an external scheduler (Quartz, Hangfire) and only reports to Milvaion. " + replacementNote,
			},
			"external_job_id": schema.StringAttribute{
				Optional:    true,
				Description: "Identifier in the external scheduler. Required when is_external is true. " + replacementNote,
			},
		},
	}
}

func (r *jobResource) Configure(_ context.Context, req resource.ConfigureRequest, resp *resource.ConfigureResponse) {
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

func (r *jobResource) ValidateConfig(ctx context.Context, req resource.ValidateConfigRequest, resp *resource.ValidateConfigResponse) {
	var m jobModel
	resp.Diagnostics.Append(req.Config.Get(ctx, &m)...)
	if resp.Diagnostics.HasError() {
		return
	}
	if m.CronExpression.IsUnknown() || m.ExecuteAt.IsUnknown() || m.IsExternal.IsUnknown() {
		return
	}
	for _, p := range m.validateSchedule() {
		resp.Diagnostics.AddError("Invalid job schedule", p)
	}
}

// ModifyPlan marks the id unknown when a change cannot be made in place. The API has no update for the worker or
// the external scheduler of a job, so Update replaces the job itself instead of leaving it to Terraform: a
// destroy and create would delete the job first and leave every workflow that runs it pointing at a job that no
// longer exists, because workflows reference jobs by id.
func (r *jobResource) ModifyPlan(ctx context.Context, req resource.ModifyPlanRequest, resp *resource.ModifyPlanResponse) {
	if req.State.Raw.IsNull() || req.Plan.Raw.IsNull() {
		return
	}
	var plan, state jobModel
	resp.Diagnostics.Append(req.Plan.Get(ctx, &plan)...)
	resp.Diagnostics.Append(req.State.Get(ctx, &state)...)
	if resp.Diagnostics.HasError() {
		return
	}
	changed := replacedBy(&plan, &state)
	if len(changed) == 0 {
		return
	}
	resp.Diagnostics.Append(resp.Plan.SetAttribute(ctx, path.Root("id"), types.StringUnknown())...)
	resp.Diagnostics.AddWarning("Milvaion job will be replaced",
		fmt.Sprintf("Job %q (%s): %s cannot be changed in place. Apply creates a new job with a new id, points every "+
			"workflow step that runs the old job at the new one, then deletes the old job. Runs recorded under the old job "+
			"are not moved, and an unpublished workflow draft keeps the old job.",
			state.Name.ValueString(), state.ID.ValueString(), strings.Join(changed, ", ")))
}

func (r *jobResource) Create(ctx context.Context, req resource.CreateRequest, resp *resource.CreateResponse) {
	var plan jobModel
	resp.Diagnostics.Append(req.Plan.Get(ctx, &plan)...)
	if resp.Diagnostics.HasError() {
		return
	}
	body, diags := plan.createBody(ctx)
	resp.Diagnostics.Append(diags...)
	if resp.Diagnostics.HasError() {
		return
	}
	id, err := r.client.CreateJob(ctx, body)
	if err != nil {
		resp.Diagnostics.AddError("Creating job failed", err.Error())
		return
	}
	job, err := r.client.GetJob(ctx, id)
	if err != nil {
		resp.Diagnostics.AddError("Reading the created job failed", fmt.Sprintf("job %s was created but could not be read back: %v", id, err))
		// Save the id so the next apply does not create a duplicate.
		plan.ID = types.StringValue(id)
		resp.Diagnostics.Append(resp.State.Set(ctx, &plan)...)
		return
	}
	resp.Diagnostics.Append(plan.readFrom(ctx, job, false)...)
	resp.Diagnostics.Append(resp.State.Set(ctx, &plan)...)
}

func (r *jobResource) Read(ctx context.Context, req resource.ReadRequest, resp *resource.ReadResponse) {
	var state jobModel
	resp.Diagnostics.Append(req.State.Get(ctx, &state)...)
	if resp.Diagnostics.HasError() {
		return
	}
	job, err := r.client.GetJob(ctx, state.ID.ValueString())
	if client.IsNotFound(err) {
		resp.State.RemoveResource(ctx)
		return
	}
	if err != nil {
		resp.Diagnostics.AddError("Reading job failed", err.Error())
		return
	}
	// After an import only the id is known: read every attribute.
	imported := state.Name.IsNull()
	resp.Diagnostics.Append(state.readFrom(ctx, job, imported)...)
	resp.Diagnostics.Append(resp.State.Set(ctx, &state)...)
}

func (r *jobResource) Update(ctx context.Context, req resource.UpdateRequest, resp *resource.UpdateResponse) {
	var plan, state jobModel
	resp.Diagnostics.Append(req.Plan.Get(ctx, &plan)...)
	resp.Diagnostics.Append(req.State.Get(ctx, &state)...)
	if resp.Diagnostics.HasError() {
		return
	}
	if len(replacedBy(&plan, &state)) > 0 {
		r.replace(ctx, &plan, &state, resp)
		return
	}
	changes, diags := updateChanges(ctx, &plan, &state)
	resp.Diagnostics.Append(diags...)
	if resp.Diagnostics.HasError() {
		return
	}
	if len(changes) > 0 {
		if err := r.client.UpdateJob(ctx, state.ID.ValueString(), changes); err != nil {
			resp.Diagnostics.AddError("Updating job failed", err.Error())
			return
		}
	}
	job, err := r.client.GetJob(ctx, state.ID.ValueString())
	if err != nil {
		resp.Diagnostics.AddError("Reading the updated job failed", err.Error())
		return
	}
	plan.ID = state.ID
	resp.Diagnostics.Append(plan.readFrom(ctx, job, false)...)
	resp.Diagnostics.Append(resp.State.Set(ctx, &plan)...)
}

// replace creates the planned job, moves the workflow steps that run the old job to it and deletes the old job,
// in that order, so no workflow is left running a deleted job. It is what `milvaion apply` does for a replaced job.
func (r *jobResource) replace(ctx context.Context, plan, state *jobModel, resp *resource.UpdateResponse) {
	body, diags := plan.createBody(ctx)
	resp.Diagnostics.Append(diags...)
	if resp.Diagnostics.HasError() {
		return
	}
	oldID := state.ID.ValueString()
	newID, err := r.client.CreateJob(ctx, body)
	if err != nil {
		resp.Diagnostics.AddError("Creating the replacement job failed", fmt.Sprintf("job %s was kept: %v", oldID, err))
		return
	}
	repointed, err := spec.RepointJobs(ctx, r.client, map[string]string{oldID: newID}, managedTag)
	for _, w := range repointed {
		if w.HasDraft {
			resp.Diagnostics.AddWarning("Workflow draft still runs the old job",
				fmt.Sprintf("Workflow %q has an unpublished draft that runs job %s, which was deleted. Point the draft's steps %s at "+
					"the new job before publishing it.", w.Name, oldID, strings.Join(w.Steps, ", ")))
		}
	}
	switch {
	case err != nil:
		// Some workflows may already run the new job, so state follows it; the old job stays for the others.
		resp.Diagnostics.AddError("Pointing workflows at the replacement job failed",
			fmt.Sprintf("Created job %s to replace %s, but could not point every workflow at it: %v. The old job was kept; "+
				"delete it by hand once no workflow runs it.", newID, oldID, err))
	default:
		if err := r.client.DeleteJob(ctx, oldID); err != nil && !client.IsNotFound(err) {
			resp.Diagnostics.AddError("Deleting the replaced job failed",
				fmt.Sprintf("Created job %s and pointed the workflows at it, but could not delete the old job %s; delete it by hand: %v",
					newID, oldID, err))
		}
	}
	job, err := r.client.GetJob(ctx, newID)
	if err != nil {
		resp.Diagnostics.AddError("Reading the replacement job failed", fmt.Sprintf("job %s was created but could not be read back: %v", newID, err))
		plan.ID = types.StringValue(newID)
		resp.Diagnostics.Append(resp.State.Set(ctx, plan)...)
		return
	}
	resp.Diagnostics.Append(plan.readFrom(ctx, job, false)...)
	resp.Diagnostics.Append(resp.State.Set(ctx, plan)...)
}

func (r *jobResource) Delete(ctx context.Context, req resource.DeleteRequest, resp *resource.DeleteResponse) {
	var state jobModel
	resp.Diagnostics.Append(req.State.Get(ctx, &state)...)
	if resp.Diagnostics.HasError() {
		return
	}
	if _, err := r.client.GetJob(ctx, state.ID.ValueString()); client.IsNotFound(err) {
		return
	}
	if err := r.client.DeleteJob(ctx, state.ID.ValueString()); err != nil {
		resp.Diagnostics.AddError("Deleting job failed", err.Error())
	}
}

func (r *jobResource) ImportState(ctx context.Context, req resource.ImportStateRequest, resp *resource.ImportStateResponse) {
	resource.ImportStatePassthroughID(ctx, path.Root("id"), req, resp)
}
