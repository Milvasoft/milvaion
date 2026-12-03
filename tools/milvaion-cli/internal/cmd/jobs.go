package cmd

import (
	"errors"
	"fmt"

	"github.com/spf13/cobra"

	"github.com/Milvasoft/milvaion/tools/milvaion-cli/pkg/client"
)

func newJobsCommand(a *app) *cobra.Command {
	c := &cobra.Command{
		Use:   "jobs",
		Short: "Act on many jobs at once",
	}
	c.AddCommand(newJobsSwitchCommand(a, false), newJobsSwitchCommand(a, true))
	return c
}

func newJobsSwitchCommand(a *app, enable bool) *cobra.Command {
	var all bool
	var tag, worker string
	verb, done := "disable", "Disabled"
	if enable {
		verb, done = "enable", "Enabled"
	}
	c := &cobra.Command{
		Use:   verb + " [JOB...]",
		Short: "Switch jobs " + map[bool]string{true: "on", false: "off"}[enable] + ": the named ones, a tag's, a worker's, or all",
		Long: fmt.Sprintf(`Switch jobs %s in one request. JOB is a display name or id.

  milvaion jobs %[2]s --all              every job of the project
  milvaion jobs %[2]s --tag billing      every job with the tag
  milvaion jobs %[2]s --worker w1        every job of the worker
  milvaion jobs %[2]s nightly-export     the named jobs

External jobs (Quartz.NET, Hangfire) are never changed. Disabled jobs leave the
schedule at once; enabled recurring jobs resume at their next cron time. The
operation needs the ScheduledJobManagement.BulkSetActive permission and is
recorded once in the activity log.`, map[bool]string{true: "on", false: "off"}[enable], verb),
		RunE: func(cmd *cobra.Command, args []string) error {
			filters := 0
			for _, set := range []bool{all, tag != "", worker != "", len(args) > 0} {
				if set {
					filters++
				}
			}
			if filters == 0 {
				return errors.New("say which jobs: --all, --tag, --worker or job names")
			}
			if all && filters > 1 {
				return errors.New("--all cannot be combined with --tag, --worker or job names")
			}
			c, err := a.client()
			if err != nil {
				return err
			}
			ctx := cmd.Context()
			req := client.BulkActiveRequest{IsActive: enable, All: all, Tag: tag, WorkerID: worker}
			for _, ref := range args {
				id, err := resolveJobID(ctx, c, ref)
				if err != nil {
					return err
				}
				req.JobIDs = append(req.JobIDs, id)
			}
			res, err := c.SetJobsActive(ctx, req)
			if err != nil {
				return err
			}
			unchanged := res.Matched - res.Changed - res.SkippedExternal
			if unchanged < 0 {
				unchanged = 0
			}
			fmt.Fprintf(a.out, "%s %d job(s). Matched %d, already %sd %d, external left alone %d.\n", done, res.Changed, res.Matched, verb, unchanged, res.SkippedExternal)
			return nil
		},
	}
	c.Flags().BoolVar(&all, "all", false, "every job of the project")
	c.Flags().StringVar(&tag, "tag", "", "every job with this tag")
	c.Flags().StringVar(&worker, "worker", "", "every job of this worker id")
	return c
}
