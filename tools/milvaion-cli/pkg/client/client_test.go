package client

import (
	"context"
	"net/http"
	"net/http/httptest"
	"sync/atomic"
	"testing"
)

// MLV-SDK-04: the api key does not follow a redirect to another host.
func TestAPIKeyIsNotSentToAnotherHostOnRedirect(t *testing.T) {
	var leaked atomic.Value
	leaked.Store("")

	other := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		leaked.Store(r.Header.Get("X-ApiKey"))
		w.Header().Set("Content-Type", "application/json")
		_, _ = w.Write([]byte(`{"isSuccess":true,"data":[]}`))
	}))
	defer other.Close()

	api := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		// 127.0.0.1 and localhost are different hosts to the client
		http.Redirect(w, r, other.URL+r.URL.Path, http.StatusFound)
	}))
	defer api.Close()

	_, _ = New(api.URL, "mv_secret").ListWorkers(context.Background())

	if got := leaked.Load().(string); got != "" {
		t.Fatalf("the api key reached the other host: %q", got)
	}
}

func TestAPIKeyFollowsARedirectOnTheSameHost(t *testing.T) {
	var seen atomic.Value
	seen.Store("")

	var server *httptest.Server
	server = httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Query().Get("moved") == "" {
			http.Redirect(w, r, server.URL+r.URL.Path+"?moved=1", http.StatusFound)
			return
		}
		seen.Store(r.Header.Get("X-ApiKey"))
		w.Header().Set("Content-Type", "application/json")
		_, _ = w.Write([]byte(`{"isSuccess":true,"data":[]}`))
	}))
	defer server.Close()

	_, _ = New(server.URL, "mv_secret").ListWorkers(context.Background())

	if got := seen.Load().(string); got != "mv_secret" {
		t.Fatalf("X-ApiKey on the same host = %q, want mv_secret", got)
	}
}
