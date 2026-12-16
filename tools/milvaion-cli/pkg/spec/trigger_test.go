package spec

import (
	"reflect"
	"strings"
	"testing"
)

func TestTriggerSecretsRoundTrip(t *testing.T) {
	api := map[string]any{
		"url":           "wss://x",
		"headers":       map[string]any{"X-App": "plain"},
		"secretHeaders": map[string]any{"Authorization": "ws_token"},
		"http":          map[string]any{"passwordSecret": "pw", "body": "x"},
		"tables":        []any{"orders"},
	}
	file := TriggerConfigFromAPI(api).(map[string]any)
	if file["secretHeaders"].(map[string]any)["Authorization"] != "secret://ws_token" || file["http"].(map[string]any)["passwordSecret"] != "secret://pw" {
		t.Fatalf("secrets not written as references: %v", file)
	}
	if file["headers"].(map[string]any)["X-App"] != "plain" {
		t.Fatalf("a plain header was changed: %v", file)
	}
	back, err := TriggerConfigToAPI(file)
	if err != nil || !reflect.DeepEqual(back, api) {
		t.Fatalf("round trip: %v %v", err, back)
	}
	if _, err := TriggerConfigToAPI(map[string]any{"secretHeaders": map[string]any{"A": "value"}}); err == nil || !strings.Contains(err.Error(), "secretHeaders.A") {
		t.Fatalf("a literal secret header must be refused: %v", err)
	}
	if _, err := TriggerConfigToAPI(map[string]any{"connectionSecret": "secret:// "}); err == nil {
		t.Fatal("an empty reference must be refused")
	}
}

func TestTriggerKindIsNormalisedAndDefaultOmitted(t *testing.T) {
	doc := strings.Replace(minimalWorkflow, "  edges:", "  triggers:\n    - {name: hook}\n    - {name: q, kind: webSocket, config: {url: \"wss://x\"}}\n  edges:", 1)
	docs, err := parseOne(t, doc)
	if err != nil {
		t.Fatal(err)
	}
	list := docs.Workflows[0].Spec.TriggerList()
	if list[0].Kind != "Webhook" || list[1].Kind != "WebSocket" {
		t.Fatalf("kinds: %q %q", list[0].Kind, list[1].Kind)
	}
	min := docs.Workflows[0].Spec.Canonical().Minimal().TriggerList()
	if min[0].Kind != "" || min[1].Kind != "WebSocket" {
		t.Fatalf("minimal kinds: %+v", min)
	}
	if _, err := parseOne(t, strings.Replace(doc, "kind: webSocket", "kind: telepathy", 1)); err == nil {
		t.Fatal("an unknown kind must be refused")
	}
}
