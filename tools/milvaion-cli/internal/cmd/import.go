package cmd

import (
	"encoding/base64"
	"errors"
	"fmt"
	"io"
	"io/fs"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"text/tabwriter"

	"github.com/spf13/cobra"

	"github.com/Milvasoft/milvaion/tools/milvaion-cli/pkg/client"
)

// Limits of the API, checked here so a large directory fails before it is uploaded.
const (
	importMaxFiles = 200
	importMaxBytes = 5 * 1024 * 1024
)

var importSources = map[string]string{
	"n8n":        "N8n",
	"kestra":     "Kestra",
	"crontab":    "Crontab",
	"cron":       "Crontab",
	"kubernetes": "Kubernetes",
	"k8s":        "Kubernetes",
	"cronjob":    "Kubernetes",
	"hangfire":   "Hangfire",
	"quartz":     "Quartz",
	"quartznet":  "Quartz",
	"temporal":   "Temporal",
}

func newImportCommand(a *app) *cobra.Command {
	var (
		dryRun   bool
		keys     []string
		opts     client.ImportOptions
		filesOut string
		out      outputFlag
	)

	c := &cobra.Command{
		Use:   "import <source> <file|dir>...",
		Short: "Import jobs and workflows from n8n, Kestra, crontab, Kubernetes, Hangfire, Quartz.NET or Temporal",
		Long: `import reads exports of another scheduler and creates Milvaion jobs and workflows in the api key's project.

Sources: n8n, kestra, crontab, kubernetes (k8s), hangfire, quartz, temporal.

The files are read by the server, never run. Credentials in them become {{secret:...}} references;
the plan lists the secrets to create. Items that need attention are created disabled. Importing the
same files again updates or skips what an earlier import created instead of duplicating it.

  milvaion import n8n ./exports --dry-run
  milvaion import crontab crontab.txt
  milvaion import kubernetes ./manifests --key job:billing/invoice-export
  milvaion import hangfire hash.csv --target-worker billing-port --files-out stubs.zip`,
		Args: cobra.MinimumNArgs(2),
		RunE: func(cmd *cobra.Command, args []string) error {
			source, ok := importSources[strings.ToLower(strings.ReplaceAll(args[0], "-", ""))]
			if !ok {
				return fmt.Errorf("unknown source %q: use n8n, kestra, crontab, kubernetes, hangfire, quartz or temporal", args[0])
			}

			files, err := readImportFiles(args[1:])
			if err != nil {
				return err
			}

			c, err := a.client()
			if err != nil {
				return err
			}

			req := client.ImportRequest{Source: source, Files: files, Options: opts, Keys: keys}
			ctx := cmd.Context()

			if filesOut != "" {
				zip, err := c.ImportFilesZip(ctx, req)
				if err != nil {
					return fmt.Errorf("generating files: %w", err)
				}
				content, err := base64.StdEncoding.DecodeString(zip.Content)
				if err != nil {
					return err
				}
				if err := os.WriteFile(filesOut, content, 0o644); err != nil {
					return err
				}
				fmt.Fprintf(a.errOut, "Wrote %s: %s\n", filesOut, strings.Join(zip.Files, ", "))
			}

			if dryRun {
				plan, err := c.PlanImport(ctx, req)
				if err != nil {
					return fmt.Errorf("planning the import: %w", err)
				}
				return out.print(a.out, plan, func(tw *tabwriter.Writer) { printImportPlan(a.out, tw, plan) })
			}

			report, err := c.ApplyImport(ctx, req)
			if err != nil {
				return fmt.Errorf("applying the import: %w", err)
			}
			return out.print(a.out, report, func(tw *tabwriter.Writer) { printImportReport(a.out, tw, report) })
		},
	}

	c.Flags().BoolVar(&dryRun, "dry-run", false, "show the plan and change nothing")
	c.Flags().StringSliceVar(&keys, "key", nil, "import only these plan items (repeatable, e.g. workflow:abc or job:crontab.txt:12); the items they depend on come along")
	c.Flags().StringVar(&opts.HTTPWorkerID, "http-worker", "", "worker id for HTTP jobs (default: the registered HTTP worker)")
	c.Flags().StringVar(&opts.CommandWorkerID, "command-worker", "", "worker id for command jobs (default: the registered Command worker)")
	c.Flags().StringVar(&opts.SQLWorkerID, "sql-worker", "", "worker id for SQL jobs (default: the registered SQL worker)")
	c.Flags().StringVar(&opts.TargetWorkerID, "target-worker", "", "worker id that will run ported Hangfire, Quartz and Temporal jobs")
	c.Flags().StringVar(&opts.TimeZoneID, "time-zone", "", "IANA time zone of schedules that name none (default UTC)")
	c.Flags().StringVar(&opts.CrontabFormat, "crontab-format", "", "crontab only: auto, user or system")
	c.Flags().StringVar(&filesOut, "files-out", "", "write the generated files (job stubs, commands.json, sql-connections.json) to this zip")
	out.bind(c)

	return c
}

// readImportFiles reads files, and the files of directories (recursively, skipping hidden ones), as text.
func readImportFiles(paths []string) ([]client.ImportFile, error) {
	var files []client.ImportFile
	total := 0

	add := func(path, name string) error {
		if len(files) >= importMaxFiles {
			return fmt.Errorf("an import takes at most %d files", importMaxFiles)
		}
		content, err := os.ReadFile(path)
		if err != nil {
			return err
		}
		total += len(content)
		if total > importMaxBytes {
			return fmt.Errorf("the files are larger than %d MB together", importMaxBytes/1024/1024)
		}
		files = append(files, client.ImportFile{Name: filepath.ToSlash(name), Content: string(content)})
		return nil
	}

	for _, p := range paths {
		if p == "-" {
			content, err := io.ReadAll(io.LimitReader(os.Stdin, importMaxBytes+1))
			if err != nil {
				return nil, err
			}
			if len(content) > importMaxBytes {
				return nil, fmt.Errorf("standard input is larger than %d MB", importMaxBytes/1024/1024)
			}
			files = append(files, client.ImportFile{Name: "stdin", Content: string(content)})
			continue
		}

		info, err := os.Stat(p)
		if err != nil {
			return nil, err
		}
		if !info.IsDir() {
			if err := add(p, filepath.Base(p)); err != nil {
				return nil, err
			}
			continue
		}

		var found []string
		err = filepath.WalkDir(p, func(path string, d fs.DirEntry, err error) error {
			if err != nil {
				return err
			}
			if strings.HasPrefix(d.Name(), ".") && path != p {
				if d.IsDir() {
					return filepath.SkipDir
				}
				return nil
			}
			if !d.IsDir() {
				found = append(found, path)
			}
			return nil
		})
		if err != nil {
			return nil, err
		}
		sort.Strings(found)
		for _, f := range found {
			rel, _ := filepath.Rel(p, f)
			if err := add(f, rel); err != nil {
				return nil, err
			}
		}
	}

	if len(files) == 0 {
		return nil, errors.New("no files to import")
	}
	return files, nil
}

func printImportNotes(w io.Writer, indent string, notes []client.ImportNote, all bool) {
	for _, n := range notes {
		if !all && n.Level == "Info" {
			continue
		}
		mark := "-"
		switch n.Level {
		case "Attention":
			mark = "!"
		case "Unsupported":
			mark = "x"
		}
		fmt.Fprintf(w, "%s%s %s\n", indent, mark, n.Message)
	}
}

func printImportPlan(w io.Writer, tw *tabwriter.Writer, plan *client.ImportPlan) {
	fmt.Fprintln(tw, "STATUS\tACTION\tKIND\tKEY\tNAME\tSUMMARY")
	for _, it := range plan.Items {
		fmt.Fprintf(tw, "%s\t%s\t%s\t%s\t%s\t%s\n", it.Status, it.Action, it.Kind, it.Key, it.Name, it.Summary)
	}
	tw.Flush()

	for _, it := range plan.Items {
		if it.Status == "Converted" && len(it.Notes) == 0 {
			continue
		}
		fmt.Fprintf(w, "\n%s (%s)\n", it.Name, it.Status)
		printImportNotes(w, "  ", it.Notes, false)
	}

	if len(plan.Notes) > 0 {
		fmt.Fprintln(w)
		printImportNotes(w, "", plan.Notes, true)
	}

	if len(plan.Secrets) > 0 {
		fmt.Fprintln(w, "\nSecrets to create in the project (the values are not copied):")
		for _, s := range plan.Secrets {
			state := "missing"
			if s.Exists {
				state = "exists"
			}
			fmt.Fprintf(w, "  %s (%s): %s\n", s.Name, state, s.FoundIn)
		}
	}

	if len(plan.Files) > 0 {
		fmt.Fprintln(w, "\nGenerated files (--files-out stubs.zip):")
		for _, f := range plan.Files {
			fmt.Fprintf(w, "  %s  %s\n", f.Path, f.Description)
		}
	}

	s := plan.Summary
	fmt.Fprintf(w, "\nPlan: %d converted, %d need attention, %d unsupported; %d updates, %d unchanged. Nothing was changed.\n",
		s.Converted, s.NeedsAttention, s.Unsupported, s.Updates, s.Unchanged)
}

func printImportReport(w io.Writer, tw *tabwriter.Writer, report *client.ImportReport) {
	fmt.Fprintln(tw, "RESULT\tSTATE\tKIND\tNAME\tID")
	for _, it := range report.Items {
		state := "-"
		id := ""
		if it.EntityID != nil {
			id = *it.EntityID
			state = "off"
			if it.IsActive {
				state = "on"
			}
		}
		fmt.Fprintf(tw, "%s\t%s\t%s\t%s\t%s\n", it.Result, state, it.Kind, it.Name, id)
	}
	tw.Flush()

	for _, it := range report.Items {
		if len(it.Notes) == 0 {
			continue
		}
		fmt.Fprintf(w, "\n%s\n", it.Name)
		printImportNotes(w, "  ", it.Notes, false)
	}

	var missing []string
	for _, s := range report.Secrets {
		if !s.Exists {
			missing = append(missing, s.Name)
		}
	}
	if len(missing) > 0 {
		fmt.Fprintf(w, "\nCreate these secrets in the project: %s\n", strings.Join(missing, ", "))
	}

	if len(report.TriggerTokens) > 0 {
		fmt.Fprintln(w, "\nNew webhook trigger addresses (shown once; append them to your Milvaion URL):")
		for _, t := range report.TriggerTokens {
			fmt.Fprintf(w, "  %s / %s: %s\n", t.Workflow, t.Trigger, t.Path)
		}
	}

	s := report.Summary
	fmt.Fprintf(w, "\nApplied: %d converted, %d need attention (created disabled), %d not created; %d updated, %d unchanged.\n",
		s.Converted, s.NeedsAttention, s.Unsupported, s.Updates, s.Unchanged)
}
