package cmd

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"sort"
	"strings"

	"github.com/spf13/cobra"

	"github.com/Milvasoft/milvaion/tools/milvaion-cli/pkg/client"
	"github.com/Milvasoft/milvaion/tools/milvaion-cli/pkg/spec"
)

type planOptions struct {
	files      []string
	prune      bool
	managedTag string
	errOut     io.Writer
}

// fullPlan is the plan for the jobs and the workflows of the files.
type fullPlan struct {
	jobs      spec.Plan
	workflows spec.WorkflowPlan
}

func (p *fullPlan) hasChanges() bool { return p.jobs.HasChanges() || p.workflows.HasChanges() }

func (p *fullPlan) print(w io.Writer, verbose bool) {
	p.jobs.Print(w, verbose)
	if len(p.workflows.Steps) == 0 {
		return
	}
	fmt.Fprintln(w)
	p.workflows.Print(w, verbose)
	fmt.Fprintf(w, "\nWorkflows: %d to create, %d to update, %d to delete, %d unchanged.\n",
		p.workflows.Count(spec.Create), p.workflows.Count(spec.Update), p.workflows.Count(spec.Delete), p.workflows.Count(spec.NoChange))
}

func (p *fullPlan) size() int { return len(p.jobs.Steps) + len(p.workflows.Steps) }

func (o *planOptions) bind(c *cobra.Command) {
	c.Flags().StringArrayVarP(&o.files, "filename", "f", nil, "YAML file or directory of .yaml/.yml files to read, or - for stdin (repeatable)")
	c.Flags().BoolVar(&o.prune, "prune", false, "delete managed jobs and workflows that are not in the files")
	c.Flags().StringVar(&o.managedTag, "managed-tag", DefaultManagedTag,
		"tag that marks jobs as managed by apply; --prune only deletes jobs carrying it. Use a different tag per repository")
	_ = c.MarkFlagRequired("filename")
}

func newApplyCommand(a *app) *cobra.Command {
	var o planOptions
	var allowReplace, dryRun, force bool
	var tokensFile string
	c := &cobra.Command{
		Use:   "apply -f FILE",
		Short: "Create or update jobs and workflows so they match the YAML files",
		Long: `Create or update jobs and workflows so they match the YAML files.

Jobs are matched by metadata.name, which is the job's display name. A job that
does not exist is created; one that differs is updated in place. Running apply
again with the same files changes nothing.

Every job apply touches gets the managed tag (default managed-by:milvaion-cli).
With --prune, managed jobs that are not in the files are deleted. Jobs created in
the dashboard do not carry the tag and are never pruned.

Some fields (worker, executeAt, external, externalJobId) cannot be changed in
place. Changing them means deleting the job and creating it again, which drops
its run history, so apply refuses unless you pass --allow-replace. Workflow steps
that run a replaced job, in any workflow on the server, are pointed at the new
job (keeping their ids and keys) before the old job is deleted.

Workflows (kind: Workflow) are matched by metadata.name too, their steps by key
and their jobs by display name, so the same files work on every server. Jobs are
applied first, then workflows. Apply refuses to change a workflow that was changed
on the server since the last apply, one it did not create that differs from the
file, or one with unpublished draft edits; --force overrides that (and discards the
draft). Nothing is changed when any workflow is refused.

--dry-run prints the plan and changes nothing, like diff.`,
		Args: cobra.NoArgs,
		RunE: func(cmd *cobra.Command, _ []string) error {
			c, err := a.client()
			if err != nil {
				return err
			}
			o.errOut = a.errOut
			plan, err := buildPlan(cmd.Context(), c, &o, cmd.InOrStdin())
			if err != nil {
				return err
			}
			if !plan.hasChanges() {
				fmt.Fprintf(a.out, "No changes. %d item(s) up to date.\n", plan.size())
				return nil
			}
			if dryRun {
				plan.print(a.out, false)
				fmt.Fprintln(a.out, "\nDry run: nothing was changed.")
				return nil
			}
			if n := plan.jobs.Count(spec.Replace); n > 0 && !allowReplace {
				plan.print(a.out, false)
				return fmt.Errorf("%d job(s) need to be replaced, which deletes their run history; re-run with --allow-replace", n)
			}
			if conflicts := plan.workflows.Conflicts(); len(conflicts) > 0 && !force {
				plan.print(a.out, false)
				names := make([]string, len(conflicts))
				for i, s := range conflicts {
					names[i] = fmt.Sprintf("%q (%s)", s.Name, s.Conflict)
				}
				return fmt.Errorf("refusing to overwrite %d workflow(s): %s. Nothing was changed. Check the diff, then re-run with --force to overwrite",
					len(conflicts), strings.Join(names, "; "))
			}
			return executeAll(cmd.Context(), c, plan, o.managedTag, force, tokensFile, a.out, a.errOut)
		},
	}
	o.bind(c)
	c.Flags().BoolVar(&allowReplace, "allow-replace", false, "allow deleting and re-creating jobs whose immutable fields changed")
	c.Flags().BoolVar(&dryRun, "dry-run", false, "print the plan and change nothing")
	c.Flags().BoolVar(&force, "force", false, "overwrite workflows that were changed on the server or have a draft")
	c.Flags().StringVar(&tokensFile, "trigger-tokens-file", "",
		"write the tokens of webhook triggers created by this run to this file (JSON, readable only by you); they are not printed")
	return c
}

func executeAll(ctx context.Context, c *client.Client, plan *fullPlan, managedTag string, force bool, tokensFile string, out, errOut io.Writer) error {
	// Jobs first, so new workflow steps can reference new jobs; deletions last, workflows before jobs, so no
	// workflow is left pointing at a deleted job.
	jobDeletes := spec.Plan{}
	jobRest := spec.Plan{}
	for _, s := range plan.jobs.Steps {
		if s.Action == spec.Delete {
			jobDeletes.Steps = append(jobDeletes.Steps, s)
		} else {
			jobRest.Steps = append(jobRest.Steps, s)
		}
	}
	done := 0
	// A replaced job is created now and its old copy deleted only after every workflow that runs it has been
	// pointed at the new one, so no workflow is left running a deleted job.
	replaced := map[string]replacement{}
	n, err := executeSteps(ctx, c, &jobRest, managedTag, out, replaced)
	done += n
	if err != nil {
		return err
	}
	oldIDs := map[string]string{}
	for oldID, r := range replaced {
		oldIDs[oldID] = r.newID
	}
	resolver := spec.JobResolverExcluding(c, oldIDs)
	var tokens []spec.CreatedTrigger
	for i := range plan.workflows.Steps {
		s := &plan.workflows.Steps[i]
		if s.Action == spec.NoChange {
			continue
		}
		res, err := spec.ApplyWorkflow(ctx, c, s, managedTag, resolver, force)
		if res != nil {
			tokens = append(tokens, res.Tokens...)
		}
		if err != nil {
			saveTokens(tokens, tokensFile, out, errOut)
			err = fmt.Errorf("%s workflow %q failed after %d change(s): %w", s.Action, s.Name, done, err)
			// The new jobs exist already; finish the replacements so no two jobs share a name.
			if rerr := finishReplacements(ctx, c, replaced, managedTag, out, errOut); rerr != nil {
				err = fmt.Errorf("%w; also: %v", err, rerr)
			}
			return err
		}
		switch s.Action {
		case spec.Create:
			fmt.Fprintf(out, "+ created  workflow %s (%s)\n", s.Name, res.ID)
		case spec.Update:
			fmt.Fprintf(out, "~ updated  workflow %s\n", s.Name)
		case spec.Delete:
			fmt.Fprintf(out, "- deleted  workflow %s (%s)\n", s.Name, s.ID)
		}
		for _, l := range res.Normalised {
			fmt.Fprintf(errOut, "warning: workflow %q: the server stored this differently from the file: %s\n", s.Name, l)
		}
		done++
	}
	saveTokens(tokens, tokensFile, out, errOut)
	if err := finishReplacements(ctx, c, replaced, managedTag, out, errOut); err != nil {
		return err
	}
	n, err = executeSteps(ctx, c, &jobDeletes, managedTag, out, nil)
	done += n
	if err != nil {
		return err
	}
	fmt.Fprintf(out, "Applied %d change(s).\n", done)
	return nil
}

// saveTokens writes the one-time tokens of new triggers to a file only the user can read. They are never printed.
func saveTokens(tokens []spec.CreatedTrigger, file string, out, errOut io.Writer) {
	if len(tokens) == 0 {
		return
	}
	if file == "" {
		for _, t := range tokens {
			// The path holds the token too, so it is not printed either.
			fmt.Fprintf(errOut, "note: created trigger %q of workflow %q; its token is shown only once and was not saved. "+
				"Pass --trigger-tokens-file next time, or rotate the token in the dashboard.\n", t.Name, t.Workflow)
		}
		return
	}
	b, err := json.MarshalIndent(tokens, "", "  ")
	if err == nil {
		err = os.WriteFile(file, append(b, '\n'), 0o600)
	}
	if err != nil {
		fmt.Fprintf(errOut, "error: could not write the trigger tokens to %s: %v. Rotate the tokens in the dashboard.\n", file, err)
		return
	}
	fmt.Fprintf(out, "Wrote the tokens of %d new trigger(s) to %s\n", len(tokens), file)
}

func newDiffCommand(a *app) *cobra.Command {
	var o planOptions
	var exitCode, verbose bool
	c := &cobra.Command{
		Use:   "diff -f FILE",
		Short: "Show what apply would change, for jobs and workflows",
		Long: `Show what apply would change, without changing anything.

With --exit-code, diff exits 0 when there is nothing to change and 2 when there
is, so a CI job can detect drift.`,
		Args: cobra.NoArgs,
		RunE: func(cmd *cobra.Command, _ []string) error {
			c, err := a.client()
			if err != nil {
				return err
			}
			o.errOut = a.errOut
			plan, err := buildPlan(cmd.Context(), c, &o, cmd.InOrStdin())
			if err != nil {
				return err
			}
			plan.print(a.out, verbose)
			if exitCode && plan.hasChanges() {
				return exitError{code: 2}
			}
			return nil
		},
	}
	o.bind(c)
	c.Flags().BoolVar(&exitCode, "exit-code", false, "exit 2 when there are changes")
	c.Flags().BoolVarP(&verbose, "verbose", "v", false, "also list unchanged jobs and workflows")
	return c
}

// readFiles parses every file named by -f.
func readFiles(paths []string, stdin io.Reader) (*spec.Documents, error) {
	all := &spec.Documents{}
	add := func(d *spec.Documents) {
		all.Jobs = append(all.Jobs, d.Jobs...)
		all.Workflows = append(all.Workflows, d.Workflows...)
	}
	for _, p := range paths {
		if p == "-" {
			docs, err := spec.ParseDocuments(stdin, "stdin")
			if err != nil {
				return nil, err
			}
			add(docs)
			continue
		}
		info, err := os.Stat(p)
		if err != nil {
			return nil, err
		}
		files := []string{p}
		if info.IsDir() {
			files = nil
			entries, err := os.ReadDir(p)
			if err != nil {
				return nil, err
			}
			for _, e := range entries {
				ext := strings.ToLower(filepath.Ext(e.Name()))
				if !e.IsDir() && (ext == ".yaml" || ext == ".yml") {
					files = append(files, filepath.Join(p, e.Name()))
				}
			}
			sort.Strings(files)
			if len(files) == 0 {
				return nil, fmt.Errorf("%s contains no .yaml or .yml files", p)
			}
		}
		for _, f := range files {
			fh, err := os.Open(f)
			if err != nil {
				return nil, err
			}
			docs, err := spec.ParseDocuments(fh, f)
			fh.Close()
			if err != nil {
				return nil, err
			}
			add(docs)
		}
	}
	// Names must be unique across files too.
	if err := all.CheckUnique(); err != nil {
		return nil, err
	}
	return all, nil
}

func buildPlan(ctx context.Context, c *client.Client, o *planOptions, stdin io.Reader) (*fullPlan, error) {
	docs, err := readFiles(o.files, stdin)
	if err != nil {
		return nil, err
	}
	if o.prune && o.managedTag == "" {
		return nil, errors.New("--prune needs a --managed-tag to tell managed jobs and workflows apart")
	}
	jobs, err := buildJobPlan(ctx, c, o, docs.Jobs)
	if err != nil {
		return nil, err
	}
	workflows, err := buildWorkflowPlan(ctx, c, o, docs.Workflows)
	if err != nil {
		return nil, err
	}
	return &fullPlan{jobs: jobs, workflows: workflows}, nil
}

func buildWorkflowPlan(ctx context.Context, c *client.Client, o *planOptions, desired []spec.Workflow) (spec.WorkflowPlan, error) {
	if len(desired) == 0 && !o.prune {
		return spec.WorkflowPlan{}, nil
	}
	rows, err := c.ListWorkflows(ctx)
	if err != nil {
		var apiErr *client.APIError
		if len(desired) == 0 && errors.As(err, &apiErr) && apiErr.HTTPStatus == 403 {
			// A key for jobs only: the files hold no workflows, so there is nothing to prune either.
			if o.errOut != nil {
				fmt.Fprintln(o.errOut, "note: the api key cannot list workflows; --prune left workflows alone")
			}
			return spec.WorkflowPlan{}, nil
		}
		return spec.WorkflowPlan{}, fmt.Errorf("listing workflows: %w", err)
	}
	byName := map[string][]client.WorkflowSummary{}
	var managed []spec.WorkflowCurrent
	for _, r := range rows {
		byName[r.Name] = append(byName[r.Name], r)
		if spec.ManagedTagOf(r.Tags, o.managedTag) {
			managed = append(managed, spec.WorkflowCurrent{ID: r.ID, Spec: spec.Workflow{Name: r.Name}, Managed: true})
		}
	}
	current := map[string]*spec.WorkflowCurrent{}
	for _, d := range desired {
		matches := byName[d.Name]
		if len(matches) == 0 {
			continue
		}
		if len(matches) > 1 {
			ids := make([]string, len(matches))
			for i, m := range matches {
				ids[i] = m.ID
			}
			return spec.WorkflowPlan{}, fmt.Errorf("%d workflows on the server are named %q (%s); rename or delete the extras so apply knows which one to manage",
				len(matches), d.Name, strings.Join(ids, ", "))
		}
		cur, err := spec.ReadWorkflow(ctx, c, matches[0].ID, o.managedTag)
		if err != nil {
			return spec.WorkflowPlan{}, fmt.Errorf("reading workflow %q: %w", d.Name, err)
		}
		current[d.Name] = cur
	}
	return spec.ComputeWorkflowPlan(desired, current, managed, o.prune), nil
}

func buildJobPlan(ctx context.Context, c *client.Client, o *planOptions, desired []spec.Job) (spec.Plan, error) {
	rows, err := c.ListJobs(ctx, "")
	if err != nil {
		return spec.Plan{}, fmt.Errorf("listing jobs: %w", err)
	}
	byName := map[string][]client.JobSummary{}
	var managed []spec.Current
	for _, r := range rows {
		byName[r.DisplayName] = append(byName[r.DisplayName], r)
		if spec.ManagedTagOf(r.Tags, o.managedTag) {
			managed = append(managed, spec.Current{ID: r.ID, Spec: spec.Job{Name: r.DisplayName}, Managed: true})
		}
	}
	current := map[string]spec.Current{}
	for _, d := range desired {
		matches := byName[d.Name]
		if len(matches) == 0 {
			continue
		}
		if len(matches) > 1 {
			ids := make([]string, len(matches))
			for i, m := range matches {
				ids[i] = m.ID
			}
			return spec.Plan{}, fmt.Errorf("%d jobs on the server are named %q (%s); rename or delete the extras so apply knows which one to manage",
				len(matches), d.Name, strings.Join(ids, ", "))
		}
		job, err := c.GetJob(ctx, matches[0].ID)
		if err != nil {
			return spec.Plan{}, fmt.Errorf("reading job %q: %w", d.Name, err)
		}
		cur, err := spec.FromAPIJob(job, o.managedTag)
		if err != nil {
			return spec.Plan{}, err
		}
		current[d.Name] = spec.Current{ID: job.ID, Spec: cur, Managed: spec.ManagedTagOf(job.Tags, o.managedTag)}
	}
	return spec.ComputePlan(desired, current, managed, o.prune), nil
}

// replacement is a job created to replace another, whose old copy is still to be deleted.
type replacement struct {
	name, newID string
}

// finishReplacements points the workflows that run a replaced job at the new job, then deletes the old jobs.
func finishReplacements(ctx context.Context, c *client.Client, replaced map[string]replacement, managedTag string, out, errOut io.Writer) error {
	if len(replaced) == 0 {
		return nil
	}
	oldIDs := map[string]string{}
	for oldID, r := range replaced {
		oldIDs[oldID] = r.newID
	}
	repointed, err := spec.RepointJobs(ctx, c, oldIDs, managedTag)
	for _, r := range repointed {
		fmt.Fprintf(out, "~ updated  workflow %s (steps %s now run the new job)\n", r.Name, strings.Join(r.Steps, ", "))
		if r.HasDraft {
			fmt.Fprintf(errOut, "warning: workflow %q has a draft that still runs the old job; publishing it would run a deleted job\n", r.Name)
		}
	}
	if err != nil {
		return fmt.Errorf("pointing workflows at the replaced jobs failed; the old jobs were kept, delete them by hand once no workflow runs them: %w", err)
	}
	ids := make([]string, 0, len(replaced))
	for id := range replaced {
		ids = append(ids, id)
	}
	sort.Strings(ids)
	for _, oldID := range ids {
		r := replaced[oldID]
		if err := c.DeleteJob(ctx, oldID); err != nil {
			return fmt.Errorf("created %s but could not delete the old job %s, delete it by hand: %w", r.newID, oldID, err)
		}
		fmt.Fprintf(out, "-/+ replaced %s (%s -> %s)\n", r.name, oldID, r.newID)
	}
	return nil
}

// executeSteps carries out job steps. With replaced set, a Replace only creates the new job and records it there;
// finishReplacements deletes the old one later.
func executeSteps(ctx context.Context, c *client.Client, plan *spec.Plan, managedTag string, out io.Writer, replaced map[string]replacement) (int, error) {
	done := 0
	for i := range plan.Steps {
		s := &plan.Steps[i]
		var err error
		switch s.Action {
		case spec.NoChange:
			continue
		case spec.Create:
			var id string
			id, err = c.CreateJob(ctx, spec.CreateBody(s.Desired, managedTag))
			if err == nil {
				fmt.Fprintf(out, "+ created  %s (%s)\n", s.Name, id)
			}
		case spec.Update:
			err = c.UpdateJob(ctx, s.ID, spec.UpdateBody(s, managedTag))
			if err == nil {
				fields := make([]string, 0, len(s.Changes))
				for _, ch := range s.Changes {
					fields = append(fields, ch.Field.Name)
				}
				if s.AddsManagedTag {
					fields = append(fields, "managed tag")
				}
				fmt.Fprintf(out, "~ updated  %s (%s)\n", s.Name, strings.Join(fields, ", "))
			}
		case spec.Replace:
			// Create first: if the new definition is rejected, the old job is still there.
			var id string
			if id, err = c.CreateJob(ctx, spec.CreateBody(s.Desired, managedTag)); err == nil && replaced != nil {
				replaced[s.ID] = replacement{name: s.Name, newID: id}
			} else if err == nil {
				if err = c.DeleteJob(ctx, s.ID); err != nil {
					err = fmt.Errorf("created %s but could not delete the old job %s, delete it by hand: %w", id, s.ID, err)
				} else {
					fmt.Fprintf(out, "-/+ replaced %s (%s -> %s)\n", s.Name, s.ID, id)
				}
			}
		case spec.Delete:
			err = c.DeleteJob(ctx, s.ID)
			if err == nil {
				fmt.Fprintf(out, "- deleted  %s (%s)\n", s.Name, s.ID)
			}
		}
		if err != nil {
			return done, fmt.Errorf("%s %q failed after %d change(s): %w", s.Action, s.Name, done, err)
		}
		done++
	}
	return done, nil
}
