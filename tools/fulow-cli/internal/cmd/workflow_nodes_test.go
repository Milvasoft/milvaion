package cmd

import (
	"strings"
	"testing"

	"github.com/Milvasoft/fulow/tools/fulow-cli/pkg/fakeapi"
)

const nodesYAML = `apiVersion: fulow/v1
kind: List
items:
  - kind: Job
    metadata: {name: extract}
    spec:
      worker: test-worker
      jobName: TestJob
      cron: "0 0 * * * *"
      concurrencyPolicy: GroupRoundRobin
      concurrencyKey: "{{ input.customerId }}"
      maxConcurrentRuns: 3
      concurrencyGroup: erp-api
      rateLimits: [{name: stripe-api, units: 2}]
  - kind: Job
    metadata: {name: load}
    spec: {worker: test-worker, jobName: OtherJob, cron: "0 0 * * * *"}
  - kind: Workflow
    metadata: {name: guarded}
    spec:
      exposeAsTool: true
      schedule: {overlapPolicy: CancelNewest, concurrencyKey: "{{ input.customerId }}", concurrencyGroup: erp-api}
      steps:
        - {key: shape, type: Transform, config: {expression: "input"}}
        - {key: kv, type: KvStore, config: {operation: get, key: k}, disabled: true}
        - key: guard
          type: TryCatch
          body:
            steps:
              - {key: risky, job: extract}
              - {key: then_load, job: load}
            edges:
              - {from: risky, to: then_load}
      edges:
        - {from: shape, to: kv}
        - {from: kv, to: guard}
`

func TestWorkflowWithNewNodeTypesAppliesAndSettles(t *testing.T) {
	srv := fakeapi.New()
	defer srv.Close()
	f := writeFile(t, nodesYAML)

	out, _, err := run(t, srv, "apply", "-f", f)
	if err != nil {
		t.Fatalf("first apply: %v\n%s", err, out)
	}
	wf := onlyWorkflow(t, srv)
	if wf["exposeAsTool"] != true || wf["overlapPolicy"] != float64(5) || wf["concurrencyGroup"] != "erp-api" {
		t.Fatalf("settings stored: exposeAsTool %v, overlapPolicy %v, concurrencyGroup %v", wf["exposeAsTool"], wf["overlapPolicy"], wf["concurrencyGroup"])
	}
	steps := wf["steps"].([]map[string]any)
	if steps[0]["nodeType"] != float64(20) || steps[1]["nodeType"] != float64(30) || steps[1]["disabled"] != true || steps[2]["nodeType"] != float64(60) {
		t.Fatalf("steps stored: %v", steps)
	}
	body := steps[2]["config"].(map[string]any)["body"].(map[string]any)
	inner := body["steps"].([]any)
	innerID := inner[0].(map[string]any)["id"]
	if len(inner) != 2 || len(body["edges"].([]any)) != 1 || innerID == "" {
		t.Fatalf("body stored: %v", body)
	}
	for _, job := range srv.Jobs {
		if job["displayName"] == "extract" && (job["concurrencyGroup"] != "erp-api" || job["concurrentExecutionPolicy"] != float64(2) || job["rateLimits"] == nil) {
			t.Fatalf("job stored: %v", job)
		}
	}

	out, _, err = run(t, srv, "apply", "-f", f)
	if err != nil || !strings.Contains(out, "No changes") {
		t.Fatalf("second apply should be a no-op, got %v:\n%s", err, out)
	}

	// A change inside the body keeps the ids of the steps in it.
	changed := strings.Replace(nodesYAML, "{key: then_load, job: load}", "{key: then_load, job: load, delaySeconds: 5}", 1)
	f2 := writeFile(t, changed)
	out, _, err = run(t, srv, "diff", "-f", f2)
	if err != nil || !strings.Contains(out, "~ step then_load: delaySeconds 0 -> 5") {
		t.Fatalf("diff after a change inside the body, %v:\n%s", err, out)
	}
	if out, _, err = run(t, srv, "apply", "-f", f2); err != nil {
		t.Fatalf("apply after the change: %v\n%s", err, out)
	}
	steps = onlyWorkflow(t, srv)["steps"].([]map[string]any)
	inner = steps[2]["config"].(map[string]any)["body"].(map[string]any)["steps"].([]any)
	if inner[0].(map[string]any)["id"] != innerID {
		t.Fatalf("step risky got a new id: %v -> %v", innerID, inner[0].(map[string]any)["id"])
	}

	// Export writes the body with job names, not ids, and reads back to the same workflow.
	out, _, err = run(t, srv, "export", "--kind", "all")
	if err != nil {
		t.Fatalf("export: %v\n%s", err, out)
	}
	for _, want := range []string{"type: TryCatch", "job: extract", "disabled: true", "exposeAsTool: true", "concurrencyGroup: erp-api", "name: stripe-api"} {
		if !strings.Contains(out, want) {
			t.Fatalf("export lacks %q:\n%s", want, out)
		}
	}
	if strings.Contains(out, "jobId") {
		t.Fatalf("export holds server ids:\n%s", out)
	}
	f3 := writeFile(t, out)
	if out, _, err = run(t, srv, "diff", "-f", f3, "--exit-code"); err != nil {
		t.Fatalf("the export differs from the server, %v:\n%s", err, out)
	}
}
