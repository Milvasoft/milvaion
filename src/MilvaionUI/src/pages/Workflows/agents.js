/**
 * Agent steps: their settings, as the API checks them, and what a run of one shows. No React in
 * here.
 */

export const AGENT = 9
export const ALL_TOOLS = '*'

export const LIMITS = {
  maxTurns: [1, 50],
  maxTokens: [1000, 10_000_000],
  maxOutputTokens: [1, 128_000],
}

const NAME = /^[a-zA-Z0-9_-]{1,64}$/
const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i
const MAX_INSTRUCTIONS = 50_000
const MAX_TOOLS = 64

/** The names the model calls a tool by: one for a job or workflow, one per tool of an MCP server. */
export function toolNames(tool) {
  if (!tool) return []
  if (tool.kind === 'Mcp') return (tool.mcpTools ?? []).map(name => `${tool.name}__${name}`)

  return [tool.name]
}

/** A name a model accepts, made from a job's or workflow's name. */
export function toolNameFrom(text, taken = []) {
  const base = (text ?? '')
    .normalize('NFD').replace(/\p{Mn}/gu, '').replace(/ı/g, 'i')
    .replace(/[^a-zA-Z0-9_-]+/g, '_').replace(/^_+|_+$/g, '')
    .toLowerCase()
    .slice(0, 60) || 'tool'

  let name = base

  for (let n = 2; taken.includes(name); n++) name = `${base}_${n}`

  return name
}

const isWhole = (value, [min, max]) => Number.isInteger(value) && value >= min && value <= max

/** What the API would refuse in the settings of an Agent step; empty when nothing. */
export function agentConfigProblems(config) {
  const problems = []
  const c = config ?? {}

  if (typeof c.connection !== 'string' || !c.connection.trim()) problems.push('needs an AI connection.')
  if (typeof c.instructions !== 'string' || !c.instructions.trim()) problems.push('needs instructions.')
  else if (c.instructions.length > MAX_INSTRUCTIONS) problems.push(`needs instructions of at most ${MAX_INSTRUCTIONS} characters.`)
  else if (c.instructions.includes('{{')) problems.push('cannot have expressions in its instructions: put the data into the input.')

  for (const [field, range] of Object.entries(LIMITS)) {
    if (c[field] != null && !isWhole(c[field], range)) problems.push(`needs ${field} from ${range[0]} to ${range[1]}.`)
  }

  const names = []

  for (const [i, tool] of (c.tools ?? []).entries()) {
    const which = `tool ${i + 1}`

    if (!tool || !NAME.test(tool.name ?? '')) {
      problems.push(`needs a name for ${which} of 1 to 64 letters, digits, '_' and '-'.`)
      continue
    }

    if (tool.kind === 'Job' || tool.kind === 'Workflow') {
      if (!GUID.test(tool.id ?? '') || /^[0-]+$/.test(tool.id)) problems.push(`needs the ${tool.kind === 'Job' ? 'job' : 'workflow'} of the tool "${tool.name}".`)
    } else if (tool.kind === 'Mcp') {
      let url = null

      try { url = new URL(tool.url) } catch { /* reported below */ }

      if (!url || !['http:', 'https:'].includes(url.protocol) || url.username || url.password || tool.url.includes('{{'))
        problems.push(`needs a web address for the MCP server "${tool.name}", without a user name or expressions.`)
      if (!(tool.mcpTools?.length > 0)) problems.push(`needs the tools of the MCP server "${tool.name}" the agent may use.`)
      for (const name of toolNames(tool)) if (!NAME.test(name)) problems.push(`cannot use "${name}": with the server's name it must be at most 64 letters, digits, '_' and '-'.`)
    } else {
      problems.push(`has a tool of an unknown kind (${which}).`)
    }

    names.push(...toolNames(tool))
  }

  if (names.length > MAX_TOOLS) problems.push(`can have at most ${MAX_TOOLS} tools.`)

  const twice = names.find((name, i) => names.indexOf(name) !== i)

  if (twice) problems.push(`uses the tool name "${twice}" more than once.`)

  for (const name of c.approveTools ?? []) {
    if (name !== ALL_TOOLS && !names.includes(name)) problems.push(`asks for a decision on "${name}", which is no tool of it.`)
  }

  return problems
}

/** Whether calls of a tool name wait for a decision. Without approveTools every call does. */
export const needsDecision = (config, name) => {
  const list = config?.approveTools

  return list == null || list.includes(ALL_TOOLS) || list.includes(name)
}

/**
 * approveTools with a name added or removed. Ticking a name in "every call waits" mode lists
 * every tool but that one, so nothing that waited stops waiting by surprise.
 */
export function withDecision(config, names, wait) {
  const all = (config?.tools ?? []).flatMap(toolNames)
  const current = config?.approveTools == null || config.approveTools.includes(ALL_TOOLS) ? all : config.approveTools
  const next = wait ? [...new Set([...current, ...names])] : current.filter(n => !names.includes(n))

  return { ...config, approveTools: next.filter(n => all.includes(n)) }
}

/* ── In a run ────────────────────────────────────────────────────────────── */

const parse = (text) => {
  if (typeof text !== 'string') return text ?? null

  try {
    return JSON.parse(text)
  } catch {
    return text
  }
}

/**
 * The iterations of an agent as a conversation: what the model said and asked for, and what each
 * tool call did, in order. `decide` is true for calls that wait for a decision.
 */
export function conversation(agent) {
  const waiting = new Set(agent?.awaitingApproval ?? [])

  return [...(agent?.iterations ?? [])]
    .sort((a, b) => a.index - b.index)
    .map(it => ({
      index: it.index,
      kind: it.kind,
      status: it.status,
      model: it.model ?? null,
      text: it.text ?? null,
      calls: it.toolCalls ?? [],
      tools: it.tools ?? [],
      toolName: it.toolName ?? null,
      arguments: parse(it.arguments),
      result: parse(it.result),
      decidedBy: it.decidedBy ?? null,
      tokens: (it.inputTokens ?? 0) + (it.outputTokens ?? 0),
      inputTokens: it.inputTokens ?? 0,
      outputTokens: it.outputTokens ?? 0,
      stopReason: it.stopReason ?? null,
      decide: waiting.has(it.index) || it.status === 'AwaitingApproval',
    }))
}

/** A token count in words: 1234 → "1.2k". */
export const tokenText = (count) => count >= 1_000_000 ? `${(count / 1_000_000).toFixed(1)}M` : count >= 1000 ? `${(count / 1000).toFixed(1)}k` : String(count ?? 0)
