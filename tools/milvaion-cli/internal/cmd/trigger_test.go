package cmd

import (
	"os"
	"path/filepath"
	"strings"
	"testing"

	"github.com/Milvasoft/milvaion/tools/milvaion-cli/pkg/fakeapi"
)

const eventTriggerWorkflow = `apiVersion: milvaion/v1
kind: List
items:
  - kind: Job
    metadata: {name: extract}
    spec: {worker: test-worker, jobName: TestJob, cron: "0 0 * * * *"}
  - kind: Workflow
    metadata: {name: on-orders}
    spec:
      steps:
        - {key: extract, job: extract}
      triggers:
        - name: orders
          kind: queue
          config:
            broker: mqtt
            url: mqtt://broker:1883
            queue: orders/#
            username: milvaion
            connectionSecret: secret://mqtt_password
        - name: changes
          kind: Database
          config:
            connectionSecret: secret://orders_db
            tables: [public.orders]
`

func TestEventTriggersApplyWithSecretReferences(t *testing.T) {
	srv := fakeapi.New()
	defer srv.Close()

	out, _, err := run(t, srv, "apply", "-f", writeFile(t, eventTriggerWorkflow))
	if err != nil {
		t.Fatalf("apply: %v\n%s", err, out)
	}
	if len(srv.Triggers) != 2 {
		t.Fatalf("want two triggers, have %v", srv.Triggers)
	}
	for _, tr := range srv.Triggers {
		config := tr["config"].(map[string]any)
		switch tr["name"] {
		case "orders":
			if tr["kind"] != "Queue" || config["connectionSecret"] != "mqtt_password" || config["broker"] != "mqtt" {
				t.Fatalf("queue trigger sent as %v", tr)
			}
		case "changes":
			if tr["kind"] != "Database" || config["connectionSecret"] != "orders_db" {
				t.Fatalf("database trigger sent as %v", tr)
			}
		}
	}

	// Applying the same file again changes nothing.
	if out, _, err = run(t, srv, "diff", "-f", writeFile(t, eventTriggerWorkflow), "--exit-code"); err != nil {
		t.Fatalf("second apply should change nothing: %v\n%s", err, out)
	}

	// A changed config is updated in place.
	changed := strings.Replace(eventTriggerWorkflow, "tables: [public.orders]", "tables: [public.orders, public.items]", 1)
	if out, _, err = run(t, srv, "apply", "-f", writeFile(t, changed)); err != nil {
		t.Fatalf("update: %v\n%s", err, out)
	}
	for _, tr := range srv.Triggers {
		if tr["name"] == "changes" && len(tr["config"].(map[string]any)["tables"].([]any)) != 2 {
			t.Fatalf("config not updated: %v", tr)
		}
	}

	// Export writes secrets back as references and never their kind's default.
	exported := filepath.Join(t.TempDir(), "export.yaml")
	if out, _, err = run(t, srv, "export", "--kind", "all", "-o", exported); err != nil {
		t.Fatalf("export: %v\n%s", err, out)
	}
	b, _ := os.ReadFile(exported)
	for _, wanted := range []string{"kind: Queue", "kind: Database", "connectionSecret: secret://mqtt_password", "connectionSecret: secret://orders_db"} {
		if !strings.Contains(string(b), wanted) {
			t.Fatalf("export lacks %q:\n%s", wanted, b)
		}
	}

	// The kind of a trigger cannot change on the server: apply replaces it.
	replaced := strings.Replace(changed, "kind: Database", "kind: WebSocket", 1)
	replaced = strings.Replace(replaced, "connectionSecret: secret://orders_db\n            tables: [public.orders, public.items]", "url: wss://stream.example.com", 1)
	if out, _, err = run(t, srv, "apply", "-f", writeFile(t, replaced)); err != nil {
		t.Fatalf("replace: %v\n%s", err, out)
	}
	kinds := map[string]any{}
	for _, tr := range srv.Triggers {
		kinds[tr["name"].(string)] = tr["kind"]
	}
	if len(srv.Triggers) != 2 || kinds["changes"] != "WebSocket" {
		t.Fatalf("trigger not replaced: %v", srv.Triggers)
	}
}

func TestEventTriggerRefusesSecretValues(t *testing.T) {
	srv := fakeapi.New()
	defer srv.Close()

	literal := strings.Replace(eventTriggerWorkflow, "secret://mqtt_password", "hunter2", 1)
	out, errOut, err := run(t, srv, "apply", "-f", writeFile(t, literal))
	if err == nil || len(srv.Triggers) != 0 {
		t.Fatalf("a secret value in a file must be refused:\n%s", out)
	}
	if !strings.Contains(out+errOut+err.Error(), "secret://") {
		t.Fatalf("the error should say how to name a secret: %v\n%s%s", err, out, errOut)
	}
	if strings.Contains(out+errOut+err.Error(), "hunter2") {
		t.Fatalf("the error repeats the secret value: %v", err)
	}
}
