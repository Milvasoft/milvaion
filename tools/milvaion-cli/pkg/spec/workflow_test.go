package spec

import (
	"bytes"
	"strings"
	"testing"
)

func parseOne(t *testing.T, doc string) (*Documents, error) {
	t.Helper()
	return ParseDocuments(strings.NewReader(doc), "test.yaml")
}

const minimalWorkflow = `apiVersion: milvaion/v1
kind: Workflow
metadata: {name: wf}
spec:
  steps:
    - {key: a, job: job-a}
    - {key: b, type: delay, config: {seconds: 5}}
  edges:
    - {from: a, to: b}
`

func TestParseWorkflowErrors(t *testing.T) {
	cases := map[string]string{
		"unknown field":     strings.Replace(minimalWorkflow, "  steps:", "  stepz: []\n  steps:", 1),
		"bad key":           strings.Replace(minimalWorkflow, "key: a,", "key: A-1,", 1),
		"edge to nowhere":   strings.Replace(minimalWorkflow, "to: b}", "to: c}", 1),
		"task without job":  strings.Replace(minimalWorkflow, "{key: a, job: job-a}", "{key: a}", 1),
		"job on a delay":    strings.Replace(minimalWorkflow, "type: delay,", "type: delay, job: x,", 1),
		"bad enum":          strings.Replace(minimalWorkflow, "type: delay", "type: sleep", 1),
		"duplicate key":     strings.Replace(minimalWorkflow, "key: b,", "key: a,", 1),
		"five field cron":   strings.Replace(minimalWorkflow, "  steps:", "  schedule: {cron: \"0 2 * * *\"}\n  steps:", 1),
		"no steps":          "apiVersion: milvaion/v1\nkind: Workflow\nmetadata: {name: wf}\nspec: {steps: []}\n",
		"duplicate trigger": strings.Replace(minimalWorkflow, "  edges:", "  triggers: [{name: t}, {name: t}]\n  edges:", 1),
	}
	for name, doc := range cases {
		if _, err := parseOne(t, doc); err == nil {
			t.Errorf("%s: no error", name)
		}
	}
	docs, err := parseOne(t, minimalWorkflow)
	if err != nil {
		t.Fatal(err)
	}
	if docs.Workflows[0].Spec.Steps[1].Type != "Delay" {
		t.Fatalf("enum names are not normalised: %q", docs.Workflows[0].Spec.Steps[1].Type)
	}
}

func TestWorkflowEncodeRoundTrip(t *testing.T) {
	docs, err := parseOne(t, workflowFull)
	if err != nil {
		t.Fatal(err)
	}
	var buf bytes.Buffer
	if err := EncodeDocuments(&buf, docs); err != nil {
		t.Fatal(err)
	}
	again, err := parseOne(t, buf.String())
	if err != nil {
		t.Fatalf("%v\n%s", err, buf.String())
	}
	a, b := docs.Workflows[0].Spec.Canonical(), again.Workflows[0].Spec.Canonical()
	if d := DiffWorkflow(a, b); len(d) > 0 {
		t.Fatalf("round trip changed the workflow: %v\n%s", d, buf.String())
	}
	// Defaults are not written.
	for _, s := range []string{"timeZone: UTC", "maxAttempts: 1", "type: Task", "enabled: true"} {
		if strings.Contains(buf.String(), s) {
			t.Fatalf("export writes the default %q:\n%s", s, buf.String())
		}
	}
}

const workflowFull = `apiVersion: milvaion/v1
kind: Workflow
metadata: {name: full}
spec:
  description: d
  tags: [b, a]
  active: false
  failureStrategy: ContinueOnFailure
  maxStepRetries: 2
  timeoutSeconds: 600
  schedule: {cron: "0 0 2 * * *", timeZone: UTC, overlapPolicy: Queue, maxConcurrentRuns: 2, input: {x: 1}}
  inputSchema: {type: object}
  notes: [{text: hi, x: 1, y: 2}]
  steps:
    - {key: a, job: job-a, policy: {maxAttempts: 1, backoff: Fixed, retryOn: transient}, position: {x: 10, y: 20}}
    - {key: gate, type: Approval, config: {approverRoles: [Ops], channels: [email]}}
    - {key: c, type: Condition, config: {expression: "steps.a.output.ok"}}
  edges:
    - {from: a, to: gate}
    - {from: gate, to: c, fromPort: approved, label: ok, config: {x: true}}
  triggers:
    - {name: t, enabled: true, secret: S, responseTimeoutSeconds: 10}
`

func TestFingerprintIgnoresWhatTheFileLeavesAlone(t *testing.T) {
	docs, err := parseOne(t, workflowFull)
	if err != nil {
		t.Fatal(err)
	}
	server := docs.Workflows[0].Spec
	recorded := server.Fingerprint()

	file := server
	file.Notes, file.Triggers = nil, nil

	moved := server
	moved.Steps = append([]WorkflowStepSpec(nil), server.Steps...)
	moved.Steps[0].Position = &Position{X: 99, Y: 99}
	moved.Notes = []any{"other"}
	none := []WorkflowTriggerSpec{}
	moved.Triggers = &none
	if c := moved.ConflictWith(recorded, &file); c != "" {
		t.Fatalf("positions, notes and triggers the file leaves alone caused a conflict: %s", c)
	}
	if c := moved.ConflictWith(recorded, &server); c == "" {
		t.Fatal("notes and triggers the file manages changed without a conflict")
	}
	edited := server
	edited.Description = "edited"
	if c := edited.ConflictWith(recorded, &file); c == "" {
		t.Fatal("an edited description is not a conflict")
	}
}
