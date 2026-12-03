package cmd

import (
	"bytes"
	"context"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/Milvasoft/milvaion/tools/milvaion-cli/pkg/client"
)

// TestWorkflowPromotionE2E promotes jobs and a workflow from one real Milvaion to another with the same files.
// It is skipped unless MILVAION_E2E=1 and these are set:
//
//	MILVAION_E2E_URL, MILVAION_E2E_API_KEY            the "test" server
//	MILVAION_E2E_PROD_URL, MILVAION_E2E_PROD_API_KEY  the "prod" server, a different one
//	MILVAION_E2E_WORKER_ID, MILVAION_E2E_JOB_NAME     an active worker and a job type it offers, on both
//
// The keys need ScheduledJobManagement.*, WorkflowManagement.* (Trigger included) and WorkerManagement.List.
// Everything is created under a managed tag unique to the run and pruned at the end.
func TestWorkflowPromotionE2E(t *testing.T) {
	if os.Getenv("MILVAION_E2E") == "" {
		t.Skip("set MILVAION_E2E=1 to run against a real Milvaion")
	}
	testURL, testKey := os.Getenv("MILVAION_E2E_URL"), os.Getenv("MILVAION_E2E_API_KEY")
	prodURL, prodKey := os.Getenv("MILVAION_E2E_PROD_URL"), os.Getenv("MILVAION_E2E_PROD_API_KEY")
	worker, jobName := os.Getenv("MILVAION_E2E_WORKER_ID"), os.Getenv("MILVAION_E2E_JOB_NAME")
	if testURL == "" || testKey == "" || prodURL == "" || prodKey == "" || worker == "" || jobName == "" {
		t.Skip("set MILVAION_E2E_URL/_API_KEY, MILVAION_E2E_PROD_URL/_PROD_API_KEY, MILVAION_E2E_WORKER_ID and MILVAION_E2E_JOB_NAME")
	}
	t.Setenv("MILVAION_CONFIG", filepath.Join(t.TempDir(), "config.yaml"))
	t.Setenv("MILVAION_PROJECT", "")
	suffix := fmt.Sprint(time.Now().UnixNano())
	tag := "managed-by:wf-e2e-" + suffix
	ctx := context.Background()

	on := func(url, key string, args ...string) (string, error) {
		t.Setenv("MILVAION_URL", url)
		t.Setenv("MILVAION_API_KEY", key)
		var out, errOut bytes.Buffer
		root := NewRootCommand("e2e", "", "", &out, &errOut)
		root.SetArgs(append(args, "--managed-tag", tag))
		err := root.Execute()
		return out.String() + errOut.String(), err
	}
	test := func(args ...string) (string, error) { return on(testURL, testKey, args...) }
	prod := func(args ...string) (string, error) { return on(prodURL, prodKey, args...) }
	write := func(name, content string) string {
		p := filepath.Join(t.TempDir(), name)
		if err := os.WriteFile(p, []byte(content), 0o600); err != nil {
			t.Fatal(err)
		}
		return p
	}
	wfName := "wf-e2e-" + suffix
	doc := func(delay int) string {
		return fmt.Sprintf(`apiVersion: milvaion/v1
kind: List
items:
  - kind: Job
    metadata: {name: wf-e2e-extract-%[1]s}
    spec: {worker: %[2]s, jobName: %[3]s, cron: "0 0 0 1 1 *", active: false}
  - kind: Job
    metadata: {name: wf-e2e-load-%[1]s}
    spec: {worker: %[2]s, jobName: %[3]s, cron: "0 0 0 1 1 *", active: false}
  - kind: Workflow
    metadata: {name: %[4]s}
    spec:
      description: promoted by the e2e test
      tags: [e2e]
      active: false
      schedule: {cron: "0 0 3 * * *", timeZone: Europe/Istanbul, overlapPolicy: Skip, maxConcurrentRuns: 1}
      inputSchema: {type: object, properties: {day: {type: string}}}
      steps:
        - {key: extract, job: wf-e2e-extract-%[1]s, input: {day: "{{ input.day }}"}, policy: {maxAttempts: 2}}
        - {key: settle, type: Delay, config: {seconds: %[5]d}}
        - {key: approve, type: Approval, config: {title: "Load the data?", allowLinkDecision: true}}
        - {key: load, job: wf-e2e-load-%[1]s}
      edges:
        - {from: extract, to: settle}
        - {from: settle, to: approve}
        - {from: approve, to: load, fromPort: approved}
      triggers:
        - {name: from-ci, rateLimitPerMinute: 10}
`, suffix, worker, jobName, wfName, delay)
	}
	empty := write("empty.yaml", "apiVersion: milvaion/v1\nkind: List\nitems: []\n")
	t.Cleanup(func() {
		_, _ = test("apply", "-f", empty, "--prune", "--force")
		_, _ = prod("apply", "-f", empty, "--prune", "--force")
	})

	first := write("v1.yaml", doc(30))
	if out, err := test("apply", "-f", first); err != nil || !strings.Contains(out, "created  workflow "+wfName) {
		t.Fatalf("apply to test: %v\n%s", err, out)
	}
	if out, err := test("diff", "-f", first, "--exit-code"); err != nil {
		t.Fatalf("test should match the file: %v\n%s", err, out)
	}

	// Export from test and apply the export to prod.
	exported, err := test("export", "--kind", "all", "--managed")
	if err != nil {
		t.Fatalf("export: %v\n%s", err, exported)
	}
	for _, unwanted := range []string{tag, "milvaion-applied", "token"} {
		if strings.Contains(exported, unwanted) {
			t.Fatalf("export contains %q:\n%s", unwanted, exported)
		}
	}
	exportFile := write("export.yaml", exported)
	if out, err := prod("apply", "-f", exportFile, "--dry-run"); err != nil || !strings.Contains(out, "+ create workflow "+wfName) {
		t.Fatalf("dry run on prod: %v\n%s", err, out)
	}
	if out, err := prod("apply", "-f", exportFile); err != nil {
		t.Fatalf("apply to prod: %v\n%s", err, out)
	}
	if out, err := prod("diff", "-f", first, "--exit-code"); err != nil {
		t.Fatalf("prod should match the original file: %v\n%s", err, out)
	}

	// The steps of the prod workflow run prod's jobs.
	pc := client.New(prodURL, prodKey)
	prodJobs := map[string]bool{}
	rows, err := pc.ListJobs(ctx, "")
	if err != nil {
		t.Fatal(err)
	}
	for _, r := range rows {
		prodJobs[r.ID] = true
	}
	wfs, err := pc.ListWorkflows(ctx)
	if err != nil {
		t.Fatal(err)
	}
	var prodID string
	for _, w := range wfs {
		if w.Name == wfName {
			prodID = w.ID
		}
	}
	wf, err := pc.GetWorkflow(ctx, prodID)
	if err != nil {
		t.Fatal(err)
	}
	stepIDs := map[string]string{}
	for _, st := range wf.Steps {
		stepIDs[st.Key] = st.ID
		if st.JobID != nil && !prodJobs[*st.JobID] {
			t.Fatalf("step %s runs job %s, which is not a prod job", st.Key, *st.JobID)
		}
	}

	// A change goes to test, then to prod, and keeps the ids of unchanged steps.
	second := write("v2.yaml", doc(45))
	if out, err := test("apply", "-f", second); err != nil {
		t.Fatalf("apply the change to test: %v\n%s", err, out)
	}
	if out, err := prod("apply", "-f", second); err != nil || !strings.Contains(out, "updated  workflow "+wfName) {
		t.Fatalf("apply the change to prod: %v\n%s", err, out)
	}
	if wf, err = pc.GetWorkflow(ctx, prodID); err != nil {
		t.Fatal(err)
	}
	for _, st := range wf.Steps {
		if stepIDs[st.Key] != st.ID {
			t.Fatalf("step %s changed its id: %s -> %s", st.Key, stepIDs[st.Key], st.ID)
		}
	}

	// Somebody edits prod by hand: apply refuses, --force overwrites.
	if err := pc.UpdateWorkflow(ctx, prodID, map[string]any{"description": "edited in prod"}); err != nil {
		t.Fatal(err)
	}
	third := write("v3.yaml", doc(60))
	if out, err := prod("apply", "-f", third); err == nil || !strings.Contains(err.Error(), "changed on the server since the last apply") {
		t.Fatalf("want a conflict, got %v\n%s", err, out)
	}
	if wf, _ = pc.GetWorkflow(ctx, prodID); wf.Description != "edited in prod" {
		t.Fatalf("a refused apply changed the workflow: %q", wf.Description)
	}
	if out, err := prod("apply", "-f", third, "--force"); err != nil {
		t.Fatalf("apply --force: %v\n%s", err, out)
	}
	if out, err := prod("diff", "-f", third, "--exit-code"); err != nil {
		t.Fatalf("prod should match after --force: %v\n%s", err, out)
	}

	// Pruning removes the workflow before its jobs.
	out, err := prod("apply", "-f", empty, "--prune")
	if err != nil || strings.Index(out, "deleted  workflow") > strings.Index(out, "deleted  wf-e2e-") {
		t.Fatalf("prune: %v\n%s", err, out)
	}
}
