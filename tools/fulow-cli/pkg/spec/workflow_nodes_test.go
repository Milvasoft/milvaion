package spec

import (
	"bytes"
	"context"
	"encoding/json"
	"strings"
	"testing"

	"github.com/Milvasoft/fulow/tools/fulow-cli/pkg/client"
)

const bodyWorkflow = `apiVersion: fulow/v1
kind: Workflow
metadata: {name: nodes}
spec:
  exposeAsTool: true
  schedule: {overlapPolicy: CancelInProgress, maxConcurrentRuns: 2, concurrencyKey: "{{ input.customerId }}", concurrencyGroup: erp-api}
  steps:
    - {key: fetch, config: {inline: {workerId: w, jobType: HttpJob}}, input: {url: x}}
    - {key: shape, type: transform, config: {expression: "steps.fetch.result"}}
    - {key: store, type: KvStore, config: {operation: set, key: k}, disabled: true}
    - key: guard
      type: TryCatch
      body:
        steps:
          - {key: risky, job: job-a}
          - {key: after, type: Delay, config: {seconds: 1}}
        edges:
          - {from: risky, to: after}
    - key: each
      type: ForEach
      config: {items: "{{ steps.fetch.result.items }}", concurrency: 2}
      body:
        steps:
          - {key: per_item, job: job-b}
  edges:
    - {from: fetch, to: shape}
    - {from: shape, to: store}
    - {from: store, to: guard}
    - {from: guard, to: each}
`

func TestParseWorkflowNodeTypesAndBodies(t *testing.T) {
	docs, err := parseOne(t, bodyWorkflow)
	if err != nil {
		t.Fatal(err)
	}
	s := docs.Workflows[0].Spec
	if s.Steps[1].Type != "Transform" || s.Steps[2].Type != "KvStore" || !s.Steps[2].Disabled {
		t.Fatalf("steps = %+v", s.Steps)
	}
	if s.Steps[3].Body == nil || len(s.Steps[3].Body.Steps) != 2 || s.Steps[3].Body.Steps[1].Type != "Delay" {
		t.Fatalf("TryCatch body = %+v", s.Steps[3].Body)
	}
	if s.Schedule.OverlapPolicy != "CancelInProgress" || s.Schedule.ConcurrencyGroup != "erp-api" {
		t.Fatalf("schedule = %+v", s.Schedule)
	}

	// Writing and reading again keeps everything.
	var buf bytes.Buffer
	if err := EncodeDocuments(&buf, docs); err != nil {
		t.Fatal(err)
	}
	again, err := parseOne(t, buf.String())
	if err != nil {
		t.Fatalf("%v\n%s", err, buf.String())
	}
	if d := DiffWorkflow(s.Canonical(), again.Workflows[0].Spec.Canonical()); len(d) > 0 {
		t.Fatalf("round trip changed the workflow: %v\n%s", d, buf.String())
	}
	for _, want := range []string{"exposeAsTool: true", "disabled: true", "body:", "type: TryCatch", "concurrencyKey:"} {
		if !strings.Contains(buf.String(), want) {
			t.Fatalf("export lacks %q:\n%s", want, buf.String())
		}
	}
}

func TestParseWorkflowNodeErrors(t *testing.T) {
	cases := map[string]string{
		"TryCatch without body":    strings.Replace(minimalWorkflow, "type: delay, config: {seconds: 5}", "type: TryCatch", 1),
		"disabled Condition":       strings.Replace(bodyWorkflow, "type: KvStore, config: {operation: set, key: k}", "type: Condition, config: {expression: x}", 1),
		"body on a Task":           strings.Replace(bodyWorkflow, "type: ForEach\n", "job: job-c\n", 1),
		"inline and job":           strings.Replace(bodyWorkflow, "{key: fetch, config:", "{key: fetch, job: job-a, config:", 1),
		"inline inside a body":     strings.Replace(bodyWorkflow, "{key: per_item, job: job-b}", "{key: per_item, config: {inline: {workerId: w, jobType: J}}}", 1),
		"config.body":              strings.Replace(bodyWorkflow, "concurrency: 2}", "concurrency: 2, body: {}}", 1),
		"edge across a body":       strings.Replace(bodyWorkflow, "{from: guard, to: each}", "{from: guard, to: risky}", 1),
		"key used in a body twice": strings.Replace(bodyWorkflow, "{key: per_item, job: job-b}", "{key: risky, job: job-b}", 1),
		"bad concurrency group":    strings.Replace(bodyWorkflow, "erp-api", "ERP API", 1),
		"unknown node type":        strings.Replace(bodyWorkflow, "type: transform", "type: Loop", 1),
	}
	for name, doc := range cases {
		if _, err := parseOne(t, doc); err == nil {
			t.Errorf("%s: no error", name)
		}
	}
}

func TestFromAPIWorkflowReadsFixedNodeValuesAndBodies(t *testing.T) {
	jobA := "00000000-0000-0000-0000-00000000000a"
	body := map[string]any{
		"steps": []any{
			map[string]any{"id": "11111111-1111-1111-1111-111111111111", "key": "inner", "nodeType": 0, "jobId": jobA, "stepName": "inner", "order": 1, "disabled": true},
		},
		"edges": []any{},
	}
	config, _ := json.Marshal(map[string]any{"body": body})
	w := &client.Workflow{
		ID: "w", Name: "api", OverlapPolicy: json.RawMessage("4"), ConcurrencyKey: "{{ input.id }}", ExposeAsTool: true,
		Steps: []client.WorkflowStep{
			{ID: "s1", Key: "shape", NodeType: json.RawMessage("20"), Order: 1},
			{ID: "s2", Key: "guard", NodeType: json.RawMessage("60"), Order: 2, Config: config},
			{ID: "s3", Key: "kv", NodeType: json.RawMessage(`"KvStore"`), Order: 3},
		},
	}
	got, err := FromAPIWorkflowJobs(w, nil, "", map[string]string{jobA: "job-a"})
	if err != nil {
		t.Fatal(err)
	}
	s := got.Spec
	if s.Steps[0].Type != "Transform" || s.Steps[1].Type != "TryCatch" || s.Steps[2].Type != "KvStore" {
		t.Fatalf("types = %s, %s, %s", s.Steps[0].Type, s.Steps[1].Type, s.Steps[2].Type)
	}
	if s.Steps[1].Config != nil || s.Steps[1].Body == nil || s.Steps[1].Body.Steps[0].Job != "job-a" || !s.Steps[1].Body.Steps[0].Disabled {
		t.Fatalf("guard = %+v body = %+v", s.Steps[1], s.Steps[1].Body)
	}
	if s.Schedule.OverlapPolicy != "CancelInProgress" || s.Schedule.ConcurrencyKey != "{{ input.id }}" || !*s.ExposeAsTool {
		t.Fatalf("settings = %+v, exposeAsTool %v", s.Schedule, *s.ExposeAsTool)
	}

	// Applying sends the fixed values and folds the body back into config.body, keeping the inner step's id.
	jobs := func(_ context.Context, name string) (string, error) { return "id-" + name, nil }
	steps, _, err := graphBody(context.Background(), &s, map[string]string{"guard": "s2"}, map[string]string{"inner": "11111111-1111-1111-1111-111111111111"}, jobs)
	if err != nil {
		t.Fatal(err)
	}
	if steps[0]["nodeType"] != 20 || steps[1]["nodeType"] != 60 || steps[2]["nodeType"] != 30 {
		t.Fatalf("node types sent: %v %v %v", steps[0]["nodeType"], steps[1]["nodeType"], steps[2]["nodeType"])
	}
	inner := steps[1]["config"].(map[string]any)["body"].(map[string]any)["steps"].([]any)[0].(map[string]any)
	if inner["id"] != "11111111-1111-1111-1111-111111111111" || inner["jobId"] != "id-job-a" || inner["disabled"] != true {
		t.Fatalf("inner step sent as %v", inner)
	}
}

func TestOldFingerprintsStillMatch(t *testing.T) {
	docs, err := parseOne(t, workflowFull)
	if err != nil {
		t.Fatal(err)
	}
	s := docs.Workflows[0].Spec
	off := s
	off.ExposeAsTool = boolPtr(false)
	if s.Fingerprint() != off.Fingerprint() {
		t.Fatal("exposeAsTool off changes the fingerprint")
	}
}

func TestRateLimitsField(t *testing.T) {
	f, _ := FieldByName("rateLimits")
	v, err := Normalize(f, []any{map[string]any{"name": "stripe-api", "units": 2}, map[string]any{"name": "erp", "key": "{{ input.id }}"}})
	if err != nil {
		t.Fatal(err)
	}
	list := v.([]any)
	if list[0].(map[string]any)["name"] != "erp" || list[0].(map[string]any)["units"] != int64(1) || list[1].(map[string]any)["units"] != int64(2) {
		t.Fatalf("normalised = %v", v)
	}
	api := ToAPI(f, v).([]map[string]any)
	if len(api) != 2 || api[1]["name"] != "stripe-api" {
		t.Fatalf("api = %v", api)
	}
	for name, bad := range map[string]any{
		"bad name":  []any{map[string]any{"name": "Stripe API"}},
		"twice":     []any{map[string]any{"name": "a"}, map[string]any{"name": "a"}},
		"no units":  []any{map[string]any{"name": "a", "units": 0}},
		"not list":  "a",
		"extra key": []any{map[string]any{"name": "a", "cost": 1}},
	} {
		if _, err := Normalize(f, bad); err == nil {
			t.Errorf("%s: no error", name)
		}
	}
	p, _ := FieldByName("concurrencyPolicy")
	if v, err := Normalize(p, "cancelnewest"); err != nil || v != "CancelNewest" || ToAPI(p, v) != 4 {
		t.Fatalf("concurrencyPolicy CancelNewest = %v, %v", v, err)
	}
}
