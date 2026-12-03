package cmd

import (
	"bytes"
	"encoding/base64"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// importAPI answers the import endpoints with canned data and records the requests.
type importAPI struct {
	*httptest.Server
	paths  []string
	bodies []map[string]any
}

func newImportAPI(t *testing.T) *importAPI {
	t.Helper()
	api := &importAPI{}
	api.Server = httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Header.Get("X-ApiKey") != "test-key" {
			w.WriteHeader(http.StatusUnauthorized)
			return
		}
		var body map[string]any
		_ = json.NewDecoder(r.Body).Decode(&body)
		api.paths = append(api.paths, r.URL.Path)
		api.bodies = append(api.bodies, body)

		var data any
		switch r.URL.Path {
		case "/api/v1/imports/plan":
			data = map[string]any{
				"source": "Crontab",
				"items": []any{
					map[string]any{"key": "job:crontab.txt:3", "kind": "Job", "name": "crontab.txt: curl", "status": "Converted", "action": "Create", "summary": "HTTP · */5 * * * *", "notes": []any{}},
					map[string]any{"key": "job:crontab.txt:5", "kind": "Job", "name": "crontab.txt: backup", "status": "NeedsAttention", "action": "Create", "summary": "Command · @daily",
						"notes": []any{map[string]any{"level": "Attention", "message": "Add 'crontab-backup' from commands.json to it, then enable the job."}}},
					map[string]any{"key": "job:crontab.txt:7", "kind": "Job", "name": "crontab.txt: listen", "status": "Unsupported", "action": "None", "notes": []any{map[string]any{"level": "Unsupported", "message": "@reboot runs when the machine starts."}}},
				},
				"secrets": []any{map[string]any{"name": "crontab-crontab.txt-password", "foundIn": "the -u password", "items": []any{"job:crontab.txt:3"}, "exists": false}},
				"notes":   []any{},
				"files":   []any{map[string]any{"path": "commands.json", "description": "Commands to add"}},
				"summary": map[string]any{"converted": 1, "needsAttention": 1, "unsupported": 1},
			}
		case "/api/v1/imports/apply":
			id := "01a23c7a-5162-73ed-89d2-bde5d6210a1b"
			data = map[string]any{
				"source": "Crontab",
				"items": []any{
					map[string]any{"key": "job:crontab.txt:3", "name": "crontab.txt: curl", "kind": "Job", "status": "Converted", "result": "Created", "entityId": id, "isActive": true, "notes": []any{}},
				},
				"secrets":       []any{},
				"triggerTokens": []any{map[string]any{"workflow": "Order sync", "trigger": "orders-hook", "path": "/hooks/tok"}},
				"summary":       map[string]any{"converted": 1},
			}
		case "/api/v1/imports/files":
			data = map[string]any{"fileName": "milvaion-import-crontab.zip", "content": base64.StdEncoding.EncodeToString([]byte("PK-zip")), "files": []any{"commands.json"}}
		default:
			w.WriteHeader(http.StatusNotFound)
			return
		}
		w.Header().Set("Content-Type", "application/json")
		_ = json.NewEncoder(w).Encode(map[string]any{"isSuccess": true, "statusCode": 200, "messages": []any{}, "data": data})
	}))
	return api
}

func runImport(t *testing.T, api *importAPI, args ...string) (string, string, error) {
	t.Helper()
	t.Setenv("MILVAION_CONFIG", filepath.Join(t.TempDir(), "config.yaml"))
	t.Setenv("MILVAION_URL", api.URL)
	t.Setenv("MILVAION_API_KEY", "test-key")
	var out, errOut bytes.Buffer
	root := NewRootCommand("test", "none", "now", &out, &errOut)
	root.SetArgs(append([]string{"import"}, args...))
	err := root.Execute()
	return out.String(), errOut.String(), err
}

func writeNamed(t *testing.T, dir, name, content string) string {
	t.Helper()
	p := filepath.Join(dir, name)
	if err := os.MkdirAll(filepath.Dir(p), 0o700); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(p, []byte(content), 0o600); err != nil {
		t.Fatal(err)
	}
	return p
}

func TestImportDryRunPlansAndChangesNothing(t *testing.T) {
	api := newImportAPI(t)
	defer api.Close()
	f := writeNamed(t, t.TempDir(), "crontab.txt", "*/5 * * * * curl -fsS https://status.example.com/ping\n")

	out, _, err := runImport(t, api, "cron", f, "--dry-run", "--time-zone", "Europe/Istanbul")
	if err != nil {
		t.Fatal(err)
	}
	if len(api.paths) != 1 || api.paths[0] != "/api/v1/imports/plan" {
		t.Fatalf("a dry run only plans, got %v", api.paths)
	}
	body := api.bodies[0]
	if body["source"] != "Crontab" {
		t.Errorf("source = %v", body["source"])
	}
	files := body["files"].([]any)
	if len(files) != 1 || files[0].(map[string]any)["name"] != "crontab.txt" || !strings.Contains(files[0].(map[string]any)["content"].(string), "status.example.com") {
		t.Errorf("files = %v", files)
	}
	if body["options"].(map[string]any)["timeZoneId"] != "Europe/Istanbul" {
		t.Errorf("options = %v", body["options"])
	}
	for _, want := range []string{"NeedsAttention", "! Add 'crontab-backup'", "crontab-crontab.txt-password (missing)", "commands.json", "Nothing was changed"} {
		if !strings.Contains(out, want) {
			t.Errorf("output lacks %q:\n%s", want, out)
		}
	}
}

func TestImportAppliesSelectedKeysAndShowsTokensOnce(t *testing.T) {
	api := newImportAPI(t)
	defer api.Close()
	f := writeNamed(t, t.TempDir(), "crontab.txt", "*/5 * * * * curl https://a.example.com\n")

	out, _, err := runImport(t, api, "crontab", f, "--key", "job:crontab.txt:3")
	if err != nil {
		t.Fatal(err)
	}
	if api.paths[0] != "/api/v1/imports/apply" {
		t.Fatalf("paths = %v", api.paths)
	}
	if keys := api.bodies[0]["keys"].([]any); len(keys) != 1 || keys[0] != "job:crontab.txt:3" {
		t.Errorf("keys = %v", keys)
	}
	for _, want := range []string{"Created", "on", "/hooks/tok", "shown once"} {
		if !strings.Contains(out, want) {
			t.Errorf("output lacks %q:\n%s", want, out)
		}
	}
}

func TestImportWritesTheGeneratedFiles(t *testing.T) {
	api := newImportAPI(t)
	defer api.Close()
	dir := t.TempDir()
	f := writeNamed(t, dir, "hash.csv", "Key,Field,Value\n")
	zip := filepath.Join(dir, "stubs.zip")

	if _, _, err := runImport(t, api, "hangfire", f, "--dry-run", "--files-out", zip, "-o", "json"); err != nil {
		t.Fatal(err)
	}
	content, err := os.ReadFile(zip)
	if err != nil || string(content) != "PK-zip" {
		t.Fatalf("zip = %q, %v", content, err)
	}
}

func TestImportReadsDirectoriesAndSkipsHiddenFiles(t *testing.T) {
	dir := t.TempDir()
	writeNamed(t, dir, "b.yaml", "kind: CronJob")
	writeNamed(t, dir, "nested/a.yaml", "kind: CronJob")
	writeNamed(t, dir, ".git/config", "secret")
	writeNamed(t, dir, ".hidden.yaml", "x")

	files, err := readImportFiles([]string{dir})
	if err != nil {
		t.Fatal(err)
	}
	var names []string
	for _, f := range files {
		names = append(names, f.Name)
	}
	if strings.Join(names, ",") != "b.yaml,nested/a.yaml" {
		t.Errorf("names = %v", names)
	}
}

func TestImportRefusesUnknownSourcesAndTooMuchData(t *testing.T) {
	api := newImportAPI(t)
	defer api.Close()
	dir := t.TempDir()
	f := writeNamed(t, dir, "x.json", "{}")

	if _, _, err := runImport(t, api, "airflow", f); err == nil || !strings.Contains(err.Error(), "unknown source") {
		t.Errorf("err = %v", err)
	}

	big := writeNamed(t, dir, "big.txt", strings.Repeat("#", importMaxBytes+1))
	if _, err := readImportFiles([]string{big}); err == nil || !strings.Contains(err.Error(), "MB") {
		t.Errorf("err = %v", err)
	}
	if len(api.paths) != 0 {
		t.Errorf("nothing may be sent, got %v", api.paths)
	}
}
