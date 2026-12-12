/**
 * Agent steps: their settings, as the API checks them, and what a run of one shows. No React in
 * here.
 */

import { t } from '../../i18n'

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
const MEMORY_KEY = /^[A-Za-z0-9_.-]{1,64}$/

/** Results a knowledge base tool gives the model by default, and at most. */
export const KNOWLEDGE_TOP_K = { default: 5, range: [1, 20] }

/** What remembering the conversation starts with, and what the API allows. */
export const MEMORY_DEFAULTS = { maxMessages: 20, ttlDays: 30 }
export const MEMORY_LIMITS = { maxMessages: [2, 100], ttlDays: [1, 365] }

/** The memory settings a step starts with when remembering is turned on. */
export const defaultMemory = () => ({ keyField: '', ...MEMORY_DEFAULTS })

/** A new knowledge base tool, with a name not taken yet. */
export const newKnowledgeTool = (taken = []) => ({ kind: 'KnowledgeBase', name: toolNameFrom('search_knowledge', taken), knowledgeBase: '' })

/** What the model is told a knowledge base tool does, when the step says nothing. */
export const knowledgeToolDescription = (tool) => t('workflows:agents.knowledgeDefaultDescription', { base: tool?.knowledgeBase || '…' })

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

  if (typeof c.connection !== 'string' || !c.connection.trim()) problems.push(t('workflows:agents.problems.noConnection'))
  if (typeof c.instructions !== 'string' || !c.instructions.trim()) problems.push(t('workflows:agents.problems.noInstructions'))
  else if (c.instructions.length > MAX_INSTRUCTIONS) problems.push(t('workflows:agents.problems.instructionsTooLong', { max: MAX_INSTRUCTIONS }))
  else if (c.instructions.includes('{{')) problems.push(t('workflows:agents.problems.instructionsExpressions'))

  for (const [field, range] of Object.entries(LIMITS)) {
    if (c[field] != null && !isWhole(c[field], range)) problems.push(t('workflows:agents.problems.limit', { field, min: range[0], max: range[1] }))
  }

  const names = []

  for (const [i, tool] of (c.tools ?? []).entries()) {
    const number = i + 1

    if (!tool || !NAME.test(tool.name ?? '')) {
      problems.push(t('workflows:agents.problems.toolName', { number }))
      continue
    }

    if (tool.kind === 'Job' || tool.kind === 'Workflow') {
      if (!GUID.test(tool.id ?? '') || /^[0-]+$/.test(tool.id)) problems.push(t(tool.kind === 'Job' ? 'workflows:agents.problems.toolJob' : 'workflows:agents.problems.toolWorkflow', { name: tool.name }))
    } else if (tool.kind === 'KnowledgeBase') {
      if (typeof tool.knowledgeBase !== 'string' || !tool.knowledgeBase.trim()) problems.push(t('workflows:agents.problems.toolKnowledgeBase', { name: tool.name }))
      if (tool.topK != null && !isWhole(tool.topK, KNOWLEDGE_TOP_K.range)) problems.push(t('workflows:agents.problems.toolTopK', { name: tool.name, min: KNOWLEDGE_TOP_K.range[0], max: KNOWLEDGE_TOP_K.range[1] }))
    } else if (tool.kind === 'Mcp') {
      let url = null

      try { url = new URL(tool.url) } catch { /* reported below */ }

      if (!url || !['http:', 'https:'].includes(url.protocol) || url.username || url.password || tool.url.includes('{{'))
        problems.push(t('workflows:agents.problems.mcpUrl', { name: tool.name }))
      if (!(tool.mcpTools?.length > 0)) problems.push(t('workflows:agents.problems.mcpTools', { name: tool.name }))
      for (const name of toolNames(tool)) if (!NAME.test(name)) problems.push(t('workflows:agents.problems.mcpToolName', { name }))
    } else {
      problems.push(t('workflows:agents.problems.unknownKind', { number }))
    }

    names.push(...toolNames(tool))
  }

  if (c.memory != null) {
    const memory = c.memory

    if (typeof memory !== 'object' || Array.isArray(memory) || !MEMORY_KEY.test(memory.keyField ?? '')) problems.push(t('workflows:agents.problems.memoryKey'))

    for (const [field, range] of Object.entries(MEMORY_LIMITS)) {
      if (memory?.[field] != null && !isWhole(memory[field], range)) problems.push(t('workflows:agents.problems.memoryLimit', { field, min: range[0], max: range[1] }))
    }
  }

  if (names.length > MAX_TOOLS) problems.push(t('workflows:agents.problems.tooManyTools', { max: MAX_TOOLS }))

  const twice = names.find((name, i) => names.indexOf(name) !== i)

  if (twice) problems.push(t('workflows:agents.problems.duplicateName', { name: twice }))

  for (const name of c.approveTools ?? []) {
    if (name !== ALL_TOOLS && !names.includes(name)) problems.push(t('workflows:agents.problems.unknownDecision', { name }))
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
