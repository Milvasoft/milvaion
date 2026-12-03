package cmd

import (
	"strings"
	"testing"

	"github.com/Milvasoft/milvaion/tools/milvaion-cli/pkg/fakeapi"
)

func activeByName(srv *fakeapi.Server) map[string]bool {
	out := map[string]bool{}
	for _, j := range srv.Jobs {
		out[j["displayName"].(string)] = j["isActive"] == true
	}
	return out
}

func TestJobsDisableAndEnable(t *testing.T) {
	srv := fakeapi.New()
	defer srv.Close()
	if _, _, err := run(t, srv, "apply", "-f", writeFile(t, jobsYAML)); err != nil {
		t.Fatal(err)
	}
	// An external job is never switched.
	srv.Jobs["ext"] = map[string]any{"id": "ext", "displayName": "quartz", "isActive": true, "tags": "team-a",
		"externalJobInfo": map[string]any{"isExternal": true, "externalJobId": "DEFAULT.q"}}

	out, _, err := run(t, srv, "jobs", "disable", "--tag", "team-a")
	if err != nil {
		t.Fatal(err)
	}
	if !strings.Contains(out, "Disabled 1 job(s)") || !strings.Contains(out, "external left alone 1") {
		t.Fatalf("output: %s", out)
	}
	if got := activeByName(srv); got["every-minute"] || !got["once"] || !got["quartz"] {
		t.Fatalf("after --tag: %v", got)
	}

	if out, _, err = run(t, srv, "jobs", "disable", "--all"); err != nil || !strings.Contains(out, "Disabled 1 job(s)") {
		t.Fatalf("--all: %v %s", err, out)
	}
	if got := activeByName(srv); got["every-minute"] || got["once"] || !got["quartz"] {
		t.Fatalf("after --all: %v", got)
	}

	if out, _, err = run(t, srv, "jobs", "enable", "once"); err != nil || !strings.Contains(out, "Enabled 1 job(s)") {
		t.Fatalf("enable by name: %v %s", err, out)
	}
	if got := activeByName(srv); got["every-minute"] || !got["once"] {
		t.Fatalf("after enable once: %v", got)
	}

	if _, _, err = run(t, srv, "jobs", "enable", "--all"); err != nil {
		t.Fatal(err)
	}
	if got := activeByName(srv); !got["every-minute"] || !got["once"] {
		t.Fatalf("after enable --all: %v", got)
	}
	if srv.Requests["PUT /jobs/active"] != 4 {
		t.Fatalf("requests: %v", srv.Requests)
	}
}

func TestJobsSwitchNeedsAFilter(t *testing.T) {
	srv := fakeapi.New()
	defer srv.Close()
	if _, _, err := run(t, srv, "jobs", "disable"); err == nil || !strings.Contains(err.Error(), "--all") {
		t.Fatalf("no filter: %v", err)
	}
	if _, _, err := run(t, srv, "jobs", "disable", "--all", "--tag", "x"); err == nil {
		t.Fatal("--all with --tag must be refused")
	}
	if srv.Requests["PUT /jobs/active"] != 0 {
		t.Fatalf("a request was sent: %v", srv.Requests)
	}
}
