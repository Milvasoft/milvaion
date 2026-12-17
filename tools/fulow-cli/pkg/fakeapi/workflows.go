package fakeapi

import (
	"fmt"
	"net/http"
	"sort"
)

func (s *Server) newID() string {
	s.nextID++
	return fmt.Sprintf("00000000-0000-0000-0000-%012d", s.nextID)
}

// handleWorkflow serves the workflow endpoints. It reports whether it handled the request.
func (s *Server) handleWorkflow(w http.ResponseWriter, r *http.Request, route string, body map[string]any) bool {
	q := r.URL.Query()
	switch route {
	case "PATCH /workflows":
		rows := []map[string]any{}
		for _, wf := range s.Workflows {
			rows = append(rows, map[string]any{"id": wf["id"], "name": wf["name"], "tags": wf["tags"], "isActive": wf["isActive"],
				"version": wf["version"], "hasDraft": wf["draft"] != nil})
		}
		sort.Slice(rows, func(a, b int) bool { return fmt.Sprint(rows[a]["id"]) < fmt.Sprint(rows[b]["id"]) })
		ok(w, rows)
	case "GET /workflows/workflow":
		wf := s.Workflows[q.Get("WorkflowId")]
		if wf == nil {
			ok(w, nil)
			return true
		}
		ok(w, s.workflowDetail(wf))
	case "POST /workflows/workflow":
		id := s.newID()
		wf := map[string]any{"id": id, "version": 1, "draft": nil}
		for _, k := range []string{"name", "description", "tags", "isActive", "failureStrategy", "maxStepRetries", "maxRetryAfter",
			"timeoutSeconds", "cronExpression", "timeZoneId", "overlapPolicy", "maxConcurrentRuns", "concurrencyKey", "concurrencyGroup",
			"deadlineSeconds", "scheduleInput", "exposeAsTool", "inputSchema", "notes"} {
			wf[k] = body[k]
		}
		if msg := s.setGraph(wf, body["steps"], body["edges"]); msg != "" {
			fail(w, msg)
			return true
		}
		s.Workflows[id] = wf
		ok(w, id)
	case "PUT /workflows/workflow":
		id := fmt.Sprint(body["workflowId"])
		wf := s.Workflows[id]
		if wf == nil {
			fail(w, "Workflow not found.")
			return true
		}
		steps, stepsSet := updated(body, "steps")
		edges, edgesSet := updated(body, "edges")
		if stepsSet != edgesSet {
			fail(w, "Steps and edges must be updated together. Send both, or neither.")
			return true
		}
		for k := range body {
			if k == "workflowId" || k == "publish" || k == "steps" || k == "edges" {
				continue
			}
			if v, set := updated(body, k); set {
				wf[k] = v
			}
		}
		if stepsSet {
			if msg := s.setGraph(wf, steps, edges); msg != "" {
				fail(w, msg)
				return true
			}
			wf["version"] = wf["version"].(int) + 1
		}
		ok(w, id)
	case "DELETE /workflows/workflow":
		id := q.Get("WorkflowId")
		if s.Workflows[id] == nil {
			fail(w, "Workflow not found.")
			return true
		}
		delete(s.Workflows, id)
		ok(w, id)
	case "DELETE /workflows/workflow/draft":
		if wf := s.Workflows[q.Get("WorkflowId")]; wf != nil {
			wf["draft"] = nil
		}
		ok(w, true)
	case "GET /workflows/workflow/triggers":
		rows := []map[string]any{}
		for _, t := range s.Triggers {
			if t["workflowId"] == q.Get("WorkflowId") {
				rows = append(rows, t)
			}
		}
		sort.Slice(rows, func(a, b int) bool { return fmt.Sprint(rows[a]["id"]) < fmt.Sprint(rows[b]["id"]) })
		ok(w, rows)
	case "POST /workflows/workflow/triggers":
		if body["secretName"] == "missing_secret" {
			fail(w, "The project has no secret with that name.")
			return true
		}
		id := s.newID()
		rate := body["rateLimitPerMinute"]
		if rate == nil {
			rate = 60
		}
		kind := body["kind"]
		if kind == nil {
			kind = "Webhook"
		}
		s.Triggers[id] = map[string]any{"id": id, "workflowId": body["workflowId"], "name": body["name"], "kind": kind, "config": body["config"], "isEnabled": true,
			"secretName": body["secretName"], "responseTimeoutSeconds": body["responseTimeoutSeconds"], "rateLimitPerMinute": rate}
		// Like the API, the path holds the token.
		ok(w, map[string]any{"id": id, "token": "secret-token-" + id, "path": "/hooks/secret-token-" + id})
	case "PUT /workflows/workflow/triggers":
		t := s.Triggers[fmt.Sprint(body["triggerId"])]
		if t == nil {
			fail(w, "Trigger not found.")
			return true
		}
		for _, k := range []string{"name", "isEnabled", "config", "secretName", "responseTimeoutSeconds", "rateLimitPerMinute"} {
			if v, set := updated(body, k); set {
				t[k] = v
			}
		}
		ok(w, true)
	case "DELETE /workflows/workflow/triggers":
		delete(s.Triggers, q.Get("TriggerId"))
		ok(w, true)
	default:
		return false
	}
	return true
}

// SetDraft gives a workflow unpublished edits, as the designer does.
func (s *Server) SetDraft(id string) {
	s.mu.Lock()
	defer s.mu.Unlock()
	s.Workflows[id]["draft"] = map[string]any{"steps": []any{}}
}

// EditWorkflow changes a field of a workflow as somebody in the dashboard would.
func (s *Server) EditWorkflow(id, field string, value any) {
	s.mu.Lock()
	defer s.mu.Unlock()
	s.Workflows[id][field] = value
}

func updated(body map[string]any, key string) (any, bool) {
	p, ok := body[key].(map[string]any)
	if !ok || p["isUpdated"] != true {
		return nil, false
	}
	return p["value"], true
}

// setGraph stores steps and edges the way the API does: a temp id that is the id of an existing step keeps it.
func (s *Server) setGraph(wf map[string]any, rawSteps, rawEdges any) string {
	existing := map[string]bool{}
	if old, ok := wf["steps"].([]map[string]any); ok {
		for _, st := range old {
			existing[fmt.Sprint(st["id"])] = true
		}
	}
	idOf := map[string]string{}
	var steps []map[string]any
	list, _ := rawSteps.([]any)
	if len(list) == 0 {
		return "Workflow must have at least one step."
	}
	for _, x := range list {
		st := x.(map[string]any)
		temp := fmt.Sprint(st["tempId"])
		id := temp
		if !existing[temp] {
			id = s.newID()
		}
		idOf[temp] = id
		out := map[string]any{"id": id}
		for _, k := range []string{"nodeType", "jobId", "stepName", "order", "key", "config", "input", "policy", "delaySeconds", "disabled", "positionX", "positionY"} {
			out[k] = st[k]
		}
		if jid, ok := st["jobId"].(string); ok {
			job := s.Jobs[jid]
			if job == nil {
				return "Jobs not found: " + jid
			}
			out["jobDisplayName"] = job["displayName"]
		}
		steps = append(steps, out)
	}
	var edges []map[string]any
	edgeList, _ := rawEdges.([]any)
	for _, x := range edgeList {
		e := x.(map[string]any)
		edges = append(edges, map[string]any{"sourceStepId": idOf[fmt.Sprint(e["sourceTempId"])], "targetStepId": idOf[fmt.Sprint(e["targetTempId"])],
			"sourcePort": e["sourcePort"], "targetPort": e["targetPort"], "label": e["label"], "order": e["order"], "edgeConfigJson": e["edgeConfigJson"]})
	}
	wf["steps"] = steps
	wf["edges"] = edges
	return ""
}

func (s *Server) workflowDetail(wf map[string]any) map[string]any {
	out := map[string]any{}
	for k, v := range wf {
		out[k] = v
	}
	// The API looks the job names up when the workflow is read: a step whose job was deleted has none.
	if steps, ok := wf["steps"].([]map[string]any); ok {
		named := make([]map[string]any, len(steps))
		for i, st := range steps {
			c := map[string]any{}
			for k, v := range st {
				c[k] = v
			}
			if jid, ok := st["jobId"].(string); ok {
				if job := s.Jobs[jid]; job != nil {
					c["jobDisplayName"] = job["displayName"]
				} else {
					c["jobDisplayName"] = nil
				}
			}
			named[i] = c
		}
		out["steps"] = named
	}
	return out
}
