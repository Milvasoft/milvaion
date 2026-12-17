package cmd

import (
	"fmt"
	"strings"
	"text/tabwriter"

	"github.com/spf13/cobra"

	"github.com/Milvasoft/fulow/tools/fulow-cli/pkg/client"
	"github.com/Milvasoft/fulow/tools/fulow-cli/pkg/spec"
)

func newSchemaCommand(a *app) *cobra.Command {
	return &cobra.Command{
		Use:   "schema",
		Short: "Describe the " + spec.APIVersion + " job schema and the workflow node types",
		Args:  cobra.NoArgs,
		RunE: func(cmd *cobra.Command, _ []string) error {
			fmt.Fprintf(a.out, "apiVersion: %s\nkind: %s (or %s with items:)\nmetadata.name: the job's display name; apply matches jobs on it.\n\nspec fields:\n\n",
				spec.APIVersion, spec.KindJob, spec.KindJobList)
			tw := tabwriter.NewWriter(a.out, 0, 0, 2, ' ', 0)
			fmt.Fprintln(tw, "FIELD\tIN PLACE\tDESCRIPTION")
			for _, f := range spec.Fields {
				inPlace := "yes"
				if f.Update == "" {
					inPlace = "replace"
				}
				fmt.Fprintf(tw, "%s\t%s\t%s\n", f.Name, inPlace, f.Doc)
			}
			if err := tw.Flush(); err != nil {
				return err
			}
			fmt.Fprintf(a.out, "\nkind: %s: spec.steps[].type is one of these node types (Task when left out):\n\n", spec.KindWorkflow)
			tw = tabwriter.NewWriter(a.out, 0, 0, 2, ' ', 0)
			fmt.Fprintln(tw, "TYPE\tDESCRIPTION")
			for _, t := range client.WorkflowNodeTypes {
				fmt.Fprintf(tw, "%s\t%s\n", t, spec.NodeTypeDocs[t])
			}
			if err := tw.Flush(); err != nil {
				return err
			}
			fmt.Fprintf(a.out, "\nA step may set disabled: true (not Condition, Switch or Merge). ForEach and TryCatch hold steps under body: {steps, edges}.\n")
			fmt.Fprintf(a.out, "schedule.overlapPolicy: %s. schedule.concurrencyKey, schedule.concurrencyGroup and schedule.maxConcurrentRuns limit concurrent runs.\n",
				strings.Join(client.WorkflowOverlapPolicies, ", "))
			fmt.Fprintf(a.out, "triggers[].kind: %s.\n", strings.Join(spec.TriggerKinds, ", "))
			return nil
		},
	}
}
