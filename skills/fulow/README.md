# Fulow skill

An [Agent Skill](https://agentskills.io) that teaches an AI agent to use a Fulow server well through its MCP tools.

- **Claude Code:** copy this folder to `~/.claude/skills/fulow` (or `.claude/skills/fulow` in a project) and connect the Fulow MCP server (`docs/portaldocs/25-mcp-server.md`).
- **Claude Desktop / claude.ai:** zip the folder and add it under Settings → Capabilities → Skills.
- **Fulow's own assistant** reads the same files (planned, see `docs/v2/ai-agent-plan.md`, package E).

Keep tool names in step with `src/Fulow.Api/Mcp`.
