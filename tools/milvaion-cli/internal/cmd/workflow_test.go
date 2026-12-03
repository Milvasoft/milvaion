package cmd

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"github.com/Milvasoft/milvaion/tools/milvaion-cli/pkg/fakeapi"
)

const workflowYAML = `apiVersion: milvaion/v1
kind: List
items:
  - kind: Job
    metadata: {name: extract}
    spec: {worker: test-worker, jobName: TestJob, cron: "0 0 * * * *"}
  - kind: Job
    metadata: {name: load}
    spec: {worker: test-worker, jobName: OtherJob, cron: "0 0 * * * *"}
  - kind: Workflow
    metadata: {name: nightly-etl}
    spec:
      description: extract, then load
      tags: [etl]
      schedule: {cron: "0 0 2 * * *", timeZone: Europe/Istanbul, overlapPolicy: skip, maxConcurrentRuns: 1}
      inputSchema:
        type: object
        properties: {day: {type: string}}
      steps:
        - key: extract
          job: extract
          input: {day: "{{ input.day }}"}
          policy: {maxAttempts: 3, backoff: Exponential, backoffSeconds: 5}
        - key: wait
          type: Delay
          config: {seconds: 30}
        - key: load
          name: Load into the warehouse
          job: load
      edges:
        - {from: extract, to: wait}
        - {from: wait, to: load}
      triggers:
        - {name: from-ci, secret: CI_HOOK_SECRET, rateLimitPerMinute: 10}
`

func onlyWorkflow(t *testing.T, srv *fakeapi.Server) map[string]any {
	t.Helper()
	if len(srv.Workflows) != 1 {
		t.Fatalf("want one workflow, have %d", len(srv.Workflows))
	}
	for _, wf := range srv.Workflows {
		return wf
	}
	return nil
}

func TestWorkflowApplyIsIdempotentAndKeepsStepIDs(t *testing.T) {
	srv := fakeapi.New()
	defer srv.Close()
	f := writeFile(t, workflowYAML)

	out, errOut, err := run(t, srv, "apply", "-f", f)
	if err != nil {
		t.Fatalf("first apply: %v\n%s", err, out)
	}
	if !strings.Contains(out, "+ created  workflow nightly-etl") || len(srv.Jobs) != 2 || len(srv.Triggers) != 1 {
		t.Fatalf("first apply output:\n%s", out)
	}
	if strings.Contains(out+errOut, "secret-token-") {
		t.Fatalf("a trigger token was printed:\n%s\n%s", out, errOut)
	}
	if !strings.Contains(errOut, `created trigger "from-ci"`) {
		t.Fatalf("expected a note about the new trigger, got:\n%s", errOut)
	}
	wf := onlyWorkflow(t, srv)
	tags := wf["tags"].(string)
	if !strings.Contains(tags, "managed-by:milvaion-cli") || !strings.Contains(tags, "milvaion-applied:") || !strings.Contains(tags, "etl") {
		t.Fatalf("tags = %q", tags)
	}
	steps := wf["steps"].([]map[string]any)
	firstID := steps[0]["id"]

	out, _, err = run(t, srv, "apply", "-f", f)
	if err != nil || !strings.Contains(out, "No changes") {
		t.Fatalf("second apply should be a no-op, got %v:\n%s", err, out)
	}
	if _, _, err = run(t, srv, "diff", "-f", f, "--exit-code"); err != nil {
		t.Fatalf("diff --exit-code on a clean state: %v", err)
	}

	// Changing one step keeps the ids of the others, so their run history stays attached.
	changed := strings.Replace(workflowYAML, "config: {seconds: 30}", "config: {seconds: 60}", 1)
	f2 := writeFile(t, changed)
	out, _, err = run(t, srv, "diff", "-f", f2)
	if err != nil || !strings.Contains(out, `~ step wait: config {"seconds":30} -> {"seconds":60}`) {
		t.Fatalf("diff after a change, %v:\n%s", err, out)
	}
	if out, _, err = run(t, srv, "apply", "-f", f2); err != nil {
		t.Fatalf("apply after a change: %v\n%s", err, out)
	}
	steps = onlyWorkflow(t, srv)["steps"].([]map[string]any)
	if steps[0]["id"] != firstID {
		t.Fatalf("step extract got a new id: %v -> %v", firstID, steps[0]["id"])
	}
	if out, _, err = run(t, srv, "apply", "-f", f2); err != nil || !strings.Contains(out, "No changes") {
		t.Fatalf("apply after the change should settle, got %v:\n%s", err, out)
	}
}

func TestWorkflowExportPromotesToAnotherServer(t *testing.T) {
	test := fakeapi.New()
	defer test.Close()
	prod := fakeapi.New()
	defer prod.Close()
	// Different ids on each server: prod gets some unrelated records first.
	prod.Jobs["00000000-0000-0000-0000-000000000999"] = map[string]any{"id": "00000000-0000-0000-0000-000000000999", "displayName": "unrelated"}

	if out, _, err := run(t, test, "apply", "-f", writeFile(t, workflowYAML)); err != nil {
		t.Fatalf("apply to test: %v\n%s", err, out)
	}
	exported := filepath.Join(t.TempDir(), "export.yaml")
	if out, _, err := run(t, test, "export", "--kind", "all", "-o", exported); err != nil {
		t.Fatalf("export: %v\n%s", err, out)
	}
	b, _ := os.ReadFile(exported)
	text := string(b)
	for _, unwanted := range []string{"00000000-", "managed-by", "milvaion-applied", "secret-token", "token:"} {
		if strings.Contains(text, unwanted) {
			t.Fatalf("export contains %q:\n%s", unwanted, text)
		}
	}
	for _, wanted := range []string{"kind: Workflow", "key: extract", "job: extract", "from: wait", "secret: ci_hook_secret", "overlapPolicy: Skip", "backoff: exponential"} {
		if !strings.Contains(text, wanted) {
			t.Fatalf("export lacks %q:\n%s", wanted, text)
		}
	}

	out, _, err := run(t, prod, "apply", "-f", exported, "--dry-run")
	if err != nil || !strings.Contains(out, "Dry run") || len(prod.Workflows) != 0 {
		t.Fatalf("dry run changed something or failed, %v:\n%s", err, out)
	}
	if out, _, err = run(t, prod, "apply", "-f", exported); err != nil {
		t.Fatalf("apply to prod: %v\n%s", err, out)
	}
	if _, _, err = run(t, prod, "diff", "-f", exported, "--exit-code"); err != nil {
		t.Fatalf("prod differs from the exported file: %v", err)
	}
	// The original file and the export describe the same thing.
	if out, _, err = run(t, prod, "diff", "-f", writeFile(t, workflowYAML), "--exit-code"); err != nil {
		t.Fatalf("prod differs from the original file: %v\n%s", err, out)
	}
	wf := onlyWorkflow(t, prod)
	for _, st := range wf["steps"].([]map[string]any) {
		if id, ok := st["jobId"].(string); ok && prod.Jobs[id] == nil {
			t.Fatalf("step %v points at job %s, which is not a prod job", st["key"], id)
		}
	}
}

func TestWorkflowConflictsAreRefused(t *testing.T) {
	srv := fakeapi.New()
	defer srv.Close()
	f := writeFile(t, workflowYAML)
	if out, _, err := run(t, srv, "apply", "-f", f); err != nil {
		t.Fatalf("apply: %v\n%s", err, out)
	}
	wf := onlyWorkflow(t, srv)
	id := wf["id"].(string)
	changed := writeFile(t, strings.Replace(workflowYAML, "description: extract, then load", "description: new text", 1))

	// Somebody edits the workflow in the dashboard.
	srv.EditWorkflow(id, "maxStepRetries", 4)
	out, _, err := run(t, srv, "apply", "-f", changed)
	if err == nil || !strings.Contains(err.Error(), "changed on the server since the last apply") {
		t.Fatalf("want a conflict, got %v:\n%s", err, out)
	}
	if wf["description"] != "extract, then load" {
		t.Fatalf("a refused apply changed the workflow: %v", wf["description"])
	}
	if out, _, err = run(t, srv, "apply", "-f", changed, "--force"); err != nil {
		t.Fatalf("apply --force: %v\n%s", err, out)
	}
	if wf["description"] != "new text" || wf["maxStepRetries"] != float64(0) {
		t.Fatalf("--force did not overwrite: %v %v", wf["description"], wf["maxStepRetries"])
	}

	// Unpublished edits in the designer.
	srv.SetDraft(id)
	out, _, err = run(t, srv, "apply", "-f", f)
	if err == nil || !strings.Contains(err.Error(), "unpublished draft") {
		t.Fatalf("want a draft conflict, got %v:\n%s", err, out)
	}
	if out, _, err = run(t, srv, "apply", "-f", f, "--force"); err != nil {
		t.Fatalf("apply --force with a draft: %v\n%s", err, out)
	}
	if wf["draft"] != nil || srv.Requests["DELETE /workflows/workflow/draft"] != 1 {
		t.Fatalf("--force did not discard the draft")
	}
}

func TestWorkflowNotCreatedByApplyIsAdoptedOnlyWhenEqual(t *testing.T) {
	srv := fakeapi.New()
	defer srv.Close()
	f := writeFile(t, workflowYAML)
	if out, _, err := run(t, srv, "apply", "-f", f); err != nil {
		t.Fatalf("apply: %v\n%s", err, out)
	}
	wf := onlyWorkflow(t, srv)
	// Made by hand: no bookkeeping tags.
	srv.EditWorkflow(wf["id"].(string), "tags", "etl")
	out, _, err := run(t, srv, "apply", "-f", f)
	if err != nil || !strings.Contains(out, "~ updated  workflow nightly-etl") {
		t.Fatalf("an equal workflow should be adopted, got %v:\n%s", err, out)
	}
	srv.EditWorkflow(wf["id"].(string), "tags", "etl")
	srv.EditWorkflow(wf["id"].(string), "description", "made by hand")
	out, _, err = run(t, srv, "apply", "-f", f)
	if err == nil || !strings.Contains(err.Error(), "was not created by apply") {
		t.Fatalf("a different workflow must not be taken over silently, got %v:\n%s", err, out)
	}
}

func TestWorkflowTriggersAndPrune(t *testing.T) {
	srv := fakeapi.New()
	defer srv.Close()
	tokens := filepath.Join(t.TempDir(), "tokens.json")
	out, _, err := run(t, srv, "apply", "-f", writeFile(t, workflowYAML), "--trigger-tokens-file", tokens)
	if err != nil {
		t.Fatalf("apply: %v\n%s", err, out)
	}
	var saved []map[string]string
	b, _ := os.ReadFile(tokens)
	if err := json.Unmarshal(b, &saved); err != nil || len(saved) != 1 || !strings.HasPrefix(saved[0]["token"], "secret-token-") {
		t.Fatalf("tokens file: %v %s", err, b)
	}
	if strings.Contains(out, saved[0]["token"]) {
		t.Fatalf("token printed:\n%s", out)
	}

	// Without triggers in the file they are left alone.
	noTriggers := strings.Split(workflowYAML, "      triggers:")[0]
	if out, _, err = run(t, srv, "diff", "-f", writeFile(t, noTriggers), "--exit-code"); err != nil {
		t.Fatalf("omitted triggers should not be a change: %v\n%s", err, out)
	}
	// An empty list removes them; a changed one is updated in place.
	disabled := strings.Replace(workflowYAML, "rateLimitPerMinute: 10}", "rateLimitPerMinute: 10, enabled: false}", 1)
	if out, _, err = run(t, srv, "apply", "-f", writeFile(t, disabled)); err != nil {
		t.Fatalf("disable trigger: %v\n%s", err, out)
	}
	for _, tr := range srv.Triggers {
		if tr["isEnabled"] != false {
			t.Fatalf("trigger not disabled: %v", tr)
		}
	}
	if out, _, err = run(t, srv, "apply", "-f", writeFile(t, noTriggers+"      triggers: []\n")); err != nil || len(srv.Triggers) != 0 {
		t.Fatalf("triggers: [] should delete them, %v:\n%s", err, out)
	}

	// Pruning: the workflow goes before the jobs it uses.
	if out, _, err = run(t, srv, "apply", "-f", writeFile(t, jobsYAML), "--prune"); err != nil {
		t.Fatalf("prune: %v\n%s", err, out)
	}
	if len(srv.Workflows) != 0 {
		t.Fatalf("managed workflow not pruned:\n%s", out)
	}
	if i, j := strings.Index(out, "deleted  workflow"), strings.Index(out, "deleted  extract"); i < 0 || j < 0 || i > j {
		t.Fatalf("workflow should be deleted before its jobs:\n%s", out)
	}
}

func TestProjectHeader(t *testing.T) {
	srv := fakeapi.New()
	defer srv.Close()
	if _, _, err := run(t, srv, "--project", "billing", "diff", "-f", writeFile(t, workflowYAML)); err != nil {
		t.Fatal(err)
	}
	if srv.Project != "billing" {
		t.Fatalf("X-Milvaion-Project = %q", srv.Project)
	}
	t.Setenv("MILVAION_PROJECT", "ops")
	if _, _, err := run(t, srv, "diff", "-f", writeFile(t, workflowYAML)); err != nil {
		t.Fatal(err)
	}
	if srv.Project != "ops" {
		t.Fatalf("X-Milvaion-Project from the environment = %q", srv.Project)
	}
}

func TestWorkflowPartialFailureIsNotAConflictLater(t *testing.T) {
	srv := fakeapi.New()
	defer srv.Close()
	if out, _, err := run(t, srv, "apply", "-f", writeFile(t, workflowYAML)); err != nil {
		t.Fatalf("apply: %v\n%s", err, out)
	}
	// The description changes, and a second trigger names a secret the server does not have.
	broken := strings.Replace(workflowYAML, "description: extract, then load", "description: second version", 1) +
		"        - {name: second, secret: missing_secret}\n"
	_, _, err := run(t, srv, "apply", "-f", writeFile(t, broken))
	if err == nil || !strings.Contains(err.Error(), "no secret with that name") {
		t.Fatalf("want the API's error, got %v", err)
	}
	// What the failed apply did write is recorded as apply's own, so fixing the file just finishes the job.
	fixed := strings.Replace(broken, "missing_secret", "other_secret", 1)
	out, _, err := run(t, srv, "apply", "-f", writeFile(t, fixed))
	if err != nil || !strings.Contains(out, "~ updated  workflow nightly-etl") || len(srv.Triggers) != 2 {
		t.Fatalf("apply after fixing the file, %v:\n%s", err, out)
	}
}

func TestReplacedJobIsRepointedInWorkflows(t *testing.T) {
	srv := fakeapi.New()
	defer srv.Close()
	srv.Workers = append(srv.Workers, map[string]any{"workerId": "other-worker", "displayName": "Other", "status": "Active",
		"jobNames": []string{"TestJob", "OtherJob"}})
	if out, _, err := run(t, srv, "apply", "-f", writeFile(t, workflowYAML)); err != nil {
		t.Fatalf("apply: %v\n%s", err, out)
	}
	wf := onlyWorkflow(t, srv)
	stepID := func(key string) (id, job string) {
		for _, st := range onlyWorkflow(t, srv)["steps"].([]map[string]any) {
			if st["key"] == key {
				j, _ := st["jobId"].(string)
				return st["id"].(string), j
			}
		}
		t.Fatalf("no step %s", key)
		return "", ""
	}
	extractStep, oldJob := stepID("extract")
	fp := wf["tags"].(string)

	// Moving a job to another worker replaces it. The workflow is in the files but has no change of its own.
	moved := strings.Replace(workflowYAML, "spec: {worker: test-worker, jobName: TestJob", "spec: {worker: other-worker, jobName: TestJob", 1)
	out, errOut, err := run(t, srv, "apply", "-f", writeFile(t, moved), "--allow-replace")
	if err != nil {
		t.Fatalf("apply --allow-replace: %v\n%s\n%s", err, out, errOut)
	}
	id, newJob := stepID("extract")
	if id != extractStep || newJob == oldJob || srv.Jobs[newJob] == nil || srv.Jobs[oldJob] != nil {
		t.Fatalf("step extract: id %s -> %s, job %s -> %s (new exists %v, old exists %v)\n%s",
			extractStep, id, oldJob, newJob, srv.Jobs[newJob] != nil, srv.Jobs[oldJob] != nil, out)
	}
	if i, j := strings.Index(out, "steps extract now run the new job"), strings.Index(out, "-/+ replaced extract"); i < 0 || j < 0 || i > j {
		t.Fatalf("the workflow should be re-pointed before the old job is deleted:\n%s", out)
	}
	if onlyWorkflow(t, srv)["tags"].(string) != fp {
		t.Fatalf("re-pointing changed the fingerprint: %s -> %s", fp, onlyWorkflow(t, srv)["tags"])
	}
	if out, _, err = run(t, srv, "diff", "-f", writeFile(t, moved), "--exit-code"); err != nil {
		t.Fatalf("diff after the replacement: %v\n%s", err, out)
	}

	// A workflow that is not in the files is re-pointed too.
	jobsOnly := strings.Split(moved, "  - kind: Workflow")[0]
	back := strings.Replace(jobsOnly, "other-worker", "test-worker", 1)
	if out, _, err = run(t, srv, "apply", "-f", writeFile(t, back), "--allow-replace"); err != nil {
		t.Fatalf("apply jobs only: %v\n%s", err, out)
	}
	if _, j := stepID("extract"); j == newJob || srv.Jobs[j] == nil {
		t.Fatalf("workflow outside the files still runs %s (exists %v)\n%s", j, srv.Jobs[j] != nil, out)
	}
}
