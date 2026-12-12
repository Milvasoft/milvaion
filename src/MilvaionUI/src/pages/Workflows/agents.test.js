import { describe, expect, it } from 'vitest'
import { agentConfigProblems, conversation, defaultMemory, knowledgeToolDescription, needsDecision, newKnowledgeTool, normalizeAgentConfig, tokenText, toolKind, toolNameFrom, toolNames, withDecision } from './agents'

const job = { kind: 'Job', name: 'refund', id: '0193a0b0-0000-7000-8000-000000000002' }
const flow = { kind: 'Workflow', name: 'lookup', id: '0193a0b0-0000-7000-8000-000000000003' }
const mcp = { kind: 'Mcp', name: 'crm', url: 'https://mcp.example.com', mcpTools: ['find_customer', 'get_order'] }
const ok = { connection: 'main', instructions: 'Refund the duplicates.', tools: [job, flow, mcp], maxTurns: 10, maxTokens: 100000 }

describe('agentConfigProblems', () => {
  it('accepts what the API accepts', () => {
    expect(agentConfigProblems(ok)).toEqual([])
    expect(agentConfigProblems({ ...ok, approveTools: ['refund', 'crm__get_order'] })).toEqual([])
    expect(agentConfigProblems({ ...ok, approveTools: ['*'] })).toEqual([])
  })

  it.each([
    ['no connection', { connection: '' }, /AI connection/],
    ['no instructions', { instructions: ' ' }, /needs instructions/],
    ['expressions in the instructions', { instructions: 'Use {{ input.x }}' }, /no expressions|cannot have expressions/],
    ['too many turns', { maxTurns: 51 }, /maxTurns from 1 to 50/],
    ['too few tokens', { maxTokens: 999 }, /maxTokens/],
    ['a bad tool name', { tools: [{ ...job, name: 'has space' }] }, /needs a name/],
    ['a job tool without a job', { tools: [{ ...job, id: '' }] }, /needs the job/],
    ['an MCP server with a user name', { tools: [{ ...mcp, url: 'https://u:p@mcp.example.com' }] }, /web address/],
    ['an MCP server without tools', { tools: [{ ...mcp, mcpTools: [] }] }, /tools of the MCP server/],
    ['a name used twice', { tools: [job, { ...flow, name: 'refund' }] }, /more than once/],
    ['a decision on a tool that is not there', { approveTools: ['refnd'] }, /no tool of it/],
  ])('refuses %s', (_name, change, expected) => {
    expect(agentConfigProblems({ ...ok, ...change }).join(' ')).toMatch(expected)
  })
})

describe('tool names', () => {
  it('calls an MCP tool by its server and name', () => {
    expect(toolNames(mcp)).toEqual(['crm__find_customer', 'crm__get_order'])
    expect(toolNames(job)).toEqual(['refund'])
  })

  it('makes a name a model accepts, not taken yet', () => {
    expect(toolNameFrom('Refund Order (EU)')).toBe('refund_order_eu')
    expect(toolNameFrom('Sipariş Ödeme')).toBe('siparis_odeme')
    expect(toolNameFrom('lookup', ['lookup'])).toBe('lookup_2')
    expect(toolNameFrom('')).toBe('tool')
  })
})

describe('decisions', () => {
  it('waits for every call without approveTools', () => {
    expect(needsDecision(ok, 'refund')).toBe(true)
    expect(needsDecision({ ...ok, approveTools: [] }, 'refund')).toBe(false)
    expect(needsDecision({ ...ok, approveTools: ['*'] }, 'lookup')).toBe(true)
  })

  it('unticking one tool in "every call waits" keeps the others waiting', () => {
    expect(withDecision(ok, ['lookup'], false).approveTools).toEqual(['refund', 'crm__find_customer', 'crm__get_order'])
  })

  it('ticks and unticks names in a list', () => {
    const some = { ...ok, approveTools: ['refund'] }

    expect(withDecision(some, ['lookup'], true).approveTools).toEqual(['refund', 'lookup'])
    expect(withDecision(some, ['refund'], false).approveTools).toEqual([])
  })
})

describe('conversation', () => {
  it('orders the iterations and marks the calls that wait', () => {
    const agent = {
      awaitingApproval: [3],
      iterations: [
        { index: 3, kind: 'Tool', status: 'AwaitingApproval', toolName: 'refund', arguments: '{"orderId":"A"}' },
        { index: 1, kind: 'Model', status: 'Done', text: null, toolCalls: ['lookup'], inputTokens: 100, outputTokens: 20 },
        { index: 0, kind: 'Start', status: 'Done', tools: ['lookup', 'refund'] },
        { index: 2, kind: 'Tool', status: 'Done', toolName: 'lookup', arguments: '{}', result: 'plain text', decidedBy: 'root' },
      ],
    }
    const items = conversation(agent)

    expect(items.map(i => i.index)).toEqual([0, 1, 2, 3])
    expect(items[1]).toMatchObject({ calls: ['lookup'], tokens: 120 })
    expect(items[2]).toMatchObject({ result: 'plain text', decidedBy: 'root', decide: false })
    expect(items[3]).toMatchObject({ arguments: { orderId: 'A' }, decide: true })
    expect(conversation(null)).toEqual([])
  })

  it('writes token counts short', () => {
    expect(tokenText(950)).toBe('950')
    expect(tokenText(12345)).toBe('12.3k')
    expect(tokenText(2_500_000)).toBe('2.5M')
  })
})

describe('knowledge base tools and memory', () => {
  const kb = { kind: 'KnowledgeBase', name: 'search_manuals', knowledgeBase: 'manuals', topK: 5 }

  it('accepts a knowledge base tool and a memory', () => {
    expect(agentConfigProblems({ ...ok, tools: [job, kb] })).toEqual([])
    expect(agentConfigProblems({ ...ok, memory: { keyField: 'session.id', maxMessages: 20, ttlDays: 30 } })).toEqual([])
    expect(agentConfigProblems({ ...ok, memory: defaultMemory() }).join(' ')).toMatch(/conversation key/)
  })

  it.each([
    ['a tool without a base', { tools: [{ ...kb, knowledgeBase: ' ' }] }, /knowledge base of the tool/],
    ['too many results', { tools: [{ ...kb, topK: 21 }] }, /from 1 to 20 results/],
    ['a bad tool name', { tools: [{ ...kb, name: 'has space' }] }, /needs a name/],
    ['a key with spaces', { memory: { keyField: 'session id' } }, /conversation key/],
    ['too few messages', { memory: { keyField: 'sessionId', maxMessages: 1 } }, /maxMessages from 2 to 100/],
    ['too long a keep', { memory: { keyField: 'sessionId', ttlDays: 366 } }, /ttlDays from 1 to 365/],
  ])('refuses %s', (_name, change, expected) => {
    expect(agentConfigProblems({ ...ok, ...change }).join(' ')).toMatch(expected)
  })

  it('calls a knowledge base tool by its name and names new ones uniquely', () => {
    expect(toolNames(kb)).toEqual(['search_manuals'])
    expect(newKnowledgeTool(['search_knowledge'])).toEqual({ kind: 'KnowledgeBase', name: 'search_knowledge_2', knowledgeBase: '' })
    expect(knowledgeToolDescription(kb)).toBe('Searches the manuals knowledge base')
  })
})

describe('what the API decides', () => {
  const kb = { kind: 'KnowledgeBase', name: 'search_manuals', knowledgeBase: 'manuals' }
  const withKb = { ...ok, tools: [job, kb] }

  it('lets knowledge base searches run without approveTools, like the API', () => {
    expect(needsDecision(withKb, 'search_manuals')).toBe(false)
    expect(needsDecision(withKb, 'refund')).toBe(true)
    expect(needsDecision({ ...withKb, approveTools: ['*'] }, 'search_manuals')).toBe(true)
    expect(needsDecision({ ...withKb, approveTools: ['search_manuals'] }, 'search_manuals')).toBe(true)
    expect(needsDecision({ ...withKb, tools: [job, { ...kb, kind: 3 }] }, 'search_manuals')).toBe(false)
  })

  it('unticking a tool in "every call waits" does not make a knowledge search wait', () => {
    expect(withDecision(withKb, ['refund'], false).approveTools).toEqual([])
    expect(withDecision(withKb, ['search_manuals'], true).approveTools).toEqual(['refund', 'search_manuals'])
  })

  it('reads kinds saved as numbers or in another case', () => {
    expect(toolKind(3)).toBe('KnowledgeBase')
    expect(toolKind('2')).toBe('Mcp')
    expect(toolKind('knowledgebase')).toBe('KnowledgeBase')
    expect(toolKind('Robot')).toBe('Robot')

    const saved = { ...ok, tools: [{ ...job, kind: 0 }, { ...kb, kind: 3 }, { ...mcp, kind: 2 }] }

    expect(agentConfigProblems(saved)).toEqual([])
    expect(normalizeAgentConfig(saved).tools.map(t => t.kind)).toEqual(['Job', 'KnowledgeBase', 'Mcp'])
    expect(normalizeAgentConfig(ok)).toBe(ok)
    expect(toolNames({ ...mcp, kind: 2 })).toEqual(['crm__find_customer', 'crm__get_order'])
    expect(agentConfigProblems({ ...ok, tools: [{ ...job, kind: 9 }] })).toHaveLength(1)
  })
})
