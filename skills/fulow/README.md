# Fulow skill

An [Agent Skill](https://agentskills.io) that teaches an AI agent to use a Fulow server well through its MCP tools.

- **Claude Code:** copy this folder to `~/.claude/skills/fulow` (or `.claude/skills/fulow` in a project) and connect the Fulow MCP server (`docs/portaldocs/25-mcp-server.md`).
- **Claude Desktop / claude.ai:** zip the folder and add it under Settings → Capabilities → Skills.
- **Fulow's own assistant** has the same files built in: `SKILL.md` in its instructions (`SKILL.compact.md` for small models), the references through `read_guide`. Agents connected over MCP get the guide from the `fulow_guide` prompt and `read_guide`.

Keep tool names in step with `src/Fulow.Api/Mcp`.
