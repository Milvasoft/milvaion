package cmd

import (
	"fmt"
	"os"
	"sort"

	"github.com/spf13/cobra"

	"github.com/Milvasoft/milvaion/tools/milvaion-cli/pkg/client"
	"github.com/Milvasoft/milvaion/tools/milvaion-cli/pkg/spec"
)

func newExportCommand(a *app) *cobra.Command {
	var names []string
	var tag, managedTag, outFile, kind string
	var onlyManaged, includeExternal bool
	c := &cobra.Command{
		Use:   "export",
		Short: "Write the current jobs and workflows as milvaion/v1 YAML",
		Long: `Write the current jobs (and, with --kind, workflows) as milvaion/v1 YAML, ready for apply.

Use it once to bring existing jobs under version control:

  milvaion export > jobs.yaml
  milvaion apply -f jobs.yaml   # adopts them: adds the managed tag, nothing else

External jobs (reported by Quartz or Hangfire) are skipped unless you pass
--include-external, because their scheduler, not Milvaion, owns them.

--kind workflow or --kind all exports workflows: settings, schedule, input schema,
canvas notes, the definition (steps by key, jobs by display name, edges by step
key) and webhook triggers without their tokens. No server id is written, so the
file can be applied to another server, for example from test to prod:

  milvaion export --kind all -o milvaion.yaml        # against test
  milvaion apply -f milvaion.yaml                    # against prod`,
		Args: cobra.NoArgs,
		RunE: func(cmd *cobra.Command, _ []string) error {
			c, err := a.client()
			if err != nil {
				return err
			}
			docs := &spec.Documents{}
			switch kind {
			case "job", "workflow", "all":
			default:
				return fmt.Errorf("--kind %q: use job, workflow or all", kind)
			}
			wanted := map[string]bool{}
			for _, n := range names {
				wanted[n] = true
			}
			if kind != "workflow" {
				jobs, err := exportJobs(cmd, c, wanted, tag, managedTag, onlyManaged, includeExternal)
				if err != nil {
					return err
				}
				docs.Jobs = jobs
			}
			if kind != "job" {
				workflows, err := exportWorkflows(cmd, c, wanted, tag, managedTag, onlyManaged)
				if err != nil {
					return err
				}
				docs.Workflows = workflows
			}
			if len(names) > 0 && len(docs.Jobs)+len(docs.Workflows) == 0 {
				return fmt.Errorf("nothing matched %v", names)
			}
			w := a.out
			if outFile != "" {
				f, err := os.Create(outFile)
				if err != nil {
					return err
				}
				defer f.Close()
				w = f
			}
			if len(docs.Jobs)+len(docs.Workflows) == 0 {
				fmt.Fprintln(a.errOut, "Nothing to export.")
				return nil
			}
			if err := spec.EncodeDocuments(w, docs); err != nil {
				return err
			}
			if outFile != "" {
				fmt.Fprintf(a.errOut, "Exported %d job(s) and %d workflow(s) to %s\n", len(docs.Jobs), len(docs.Workflows), outFile)
			}
			return nil
		},
	}
	c.Flags().StringVar(&kind, "kind", "job", "what to export: job, workflow or all")
	c.Flags().StringArrayVar(&names, "name", nil, "export only the job or workflow with this name (repeatable)")
	c.Flags().StringVar(&tag, "tag", "", "export only jobs and workflows with this tag")
	c.Flags().BoolVar(&onlyManaged, "managed", false, "export only what carries the managed tag")
	c.Flags().StringVar(&managedTag, "managed-tag", DefaultManagedTag, "managed tag to strip from the output and to filter on with --managed")
	c.Flags().BoolVar(&includeExternal, "include-external", false, "include jobs reported by external schedulers")
	c.Flags().StringVarP(&outFile, "output-file", "o", "", "write to this file instead of standard output")
	return c
}

func exportWorkflows(cmd *cobra.Command, c *client.Client, wanted map[string]bool, tag, managedTag string, onlyManaged bool) ([]spec.Workflow, error) {
	ctx := cmd.Context()
	rows, err := c.ListWorkflows(ctx)
	if err != nil {
		return nil, fmt.Errorf("listing workflows: %w", err)
	}
	sort.Slice(rows, func(i, j int) bool { return rows[i].Name < rows[j].Name })
	var out []spec.Workflow
	for _, r := range rows {
		if len(wanted) > 0 && !wanted[r.Name] {
			continue
		}
		if tag != "" && !spec.ManagedTagOf(r.Tags, tag) {
			continue
		}
		if onlyManaged && !spec.ManagedTagOf(r.Tags, managedTag) {
			continue
		}
		cur, err := spec.ReadWorkflow(ctx, c, r.ID, managedTag)
		if err != nil {
			return nil, fmt.Errorf("reading workflow %q: %w", r.Name, err)
		}
		if cur.HasDraft {
			fmt.Fprintf(cmd.ErrOrStderr(), "note: workflow %q has unpublished draft edits; the published version was exported\n", r.Name)
		}
		out = append(out, cur.Spec)
	}
	return out, nil
}

func exportJobs(cmd *cobra.Command, c *client.Client, wanted map[string]bool, tag, managedTag string, onlyManaged, includeExternal bool) ([]spec.Job, error) {
	ctx := cmd.Context()
	{
		{
			var crit []client.Criteria
			if tag != "" {
				crit = append(crit, client.Criteria{FilterBy: "Tags", Value: tag, Type: client.FilterContains})
			}
			rows, err := c.ListJobs(ctx, "", crit...)
			if err != nil {
				return nil, err
			}
			sort.Slice(rows, func(i, j int) bool { return rows[i].DisplayName < rows[j].DisplayName })
			var jobs []spec.Job
			for _, r := range rows {
				if len(wanted) > 0 && !wanted[r.DisplayName] {
					continue
				}
				if r.IsExternal && !includeExternal {
					continue
				}
				if tag != "" && !spec.ManagedTagOf(r.Tags, tag) {
					continue
				}
				if onlyManaged && !spec.ManagedTagOf(r.Tags, managedTag) {
					continue
				}
				job, err := c.GetJob(ctx, r.ID)
				if err != nil {
					return nil, fmt.Errorf("reading job %q: %w", r.DisplayName, err)
				}
				s, err := spec.FromAPIJob(job, managedTag)
				if err != nil {
					return nil, err
				}
				jobs = append(jobs, s)
			}
			return jobs, nil
		}
	}
}
