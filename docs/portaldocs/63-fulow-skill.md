---
id: fulow-skill
title: "Fulow Skill for AI Agents"
sidebar_label: "Fulow Skill for AI Agents"
sidebar_position: 22.74
description: "The Fulow skill teaches AI agents such as Claude Code and Claude Desktop to use Fulow well through its MCP tools. The built-in assistant uses the same guide."
keywords: [fulow skill, agent skills, claude code skill, claude desktop, mcp, fulow_guide, read_guide]
---

# Fulow Skill for AI Agents

The Fulow skill is a guide for AI agents: what jobs, occurrences, workers, workflows and apps are, how to investigate a failure, how to change things safely, and which tool does what. It is an [Agent Skill](https://agentskills.io), kept in the repository under `skills/fulow`:

| File | Content |
|---|---|
| `SKILL.md` | The guide: concepts, working rules, common tasks |
| `SKILL.compact.md` | A short version for small models |
| `references/tools.md` | Every tool by group, and which ones change things |
| `references/workflows.md` | Node types, ports, expressions, retries, a worked example |
| `references/troubleshooting.md` | Failure patterns and what to check |
| `references/apps.md` | The app definition |

## In Claude Code

Copy the folder to `~/.claude/skills/fulow` (for every project) or `.claude/skills/fulow` (for one project), and connect the [MCP server](./25-mcp-server.md). Claude Code loads the skill when you talk about Fulow.

## In Claude Desktop and claude.ai

Zip the `fulow` folder and add it under **Settings → Capabilities → Skills**, then add the MCP server as a connector.

## Without Installing It

Every Fulow server serves the same guide over MCP, so agents that do not support skills get it too:

- The prompt `fulow_guide` returns the guide.
- The tool `read_guide` returns a reference by topic: `tools`, `workflows`, `troubleshooting` or `apps`.
- The server's instructions point the agent to both.

## In the Built-in Assistant

The [assistant](./36-ai-assistant.md) and the [background agent](./61-background-agent.md) have the guide in their instructions (the short version for [small models](./62-local-models.md)) and read the references with `read_guide`. The guide is part of the server image, so it always matches the server's tools; a test checks that every tool it names exists.
