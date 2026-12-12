import { describe, expect, it } from 'vitest'
import {
  KNOWLEDGE_NODE_TYPE, defaultKnowledgeConfig, findKnowledgeBase, knowledgeExpression, knowledgeOperationOf, knowledgeProblem, knowledgeProblems,
  knowledgeSourceOf, knowledgeSummary, switchKnowledgeOperation, switchKnowledgeSource,
} from './knowledgeNode'
import { NODE_TYPE, defaultConfig, findSaveErrors, portsOf } from './workflowDoc'
import { nodeTypeOf } from './nodeCatalog'

const keys = (config) => knowledgeProblems(config).map(p => p.key)

describe('knowledgeNode', () => {
  it('is a node type of the builder with success and error ports', () => {
    expect(NODE_TYPE.knowledge).toBe(KNOWLEDGE_NODE_TYPE)
    expect(nodeTypeOf(KNOWLEDGE_NODE_TYPE).id).toBe('knowledge')
    expect(defaultConfig(KNOWLEDGE_NODE_TYPE)).toEqual(defaultKnowledgeConfig())
    expect(portsOf({ nodeType: KNOWLEDGE_NODE_TYPE })).toEqual(['success', 'error'])
  })

  it('needs a base for every operation', () => {
    expect(keys(defaultKnowledgeConfig())).toEqual(['knowledgeBase', 'query'])
    expect(keys({ operation: 'nope', knowledgeBase: 'kb' })).toEqual(['operation'])
  })

  it('checks a search', () => {
    const search = { operation: 'search', knowledgeBase: 'kb', query: '{{ input.question }}' }

    expect(knowledgeProblem(search)).toBeNull()
    expect(knowledgeProblem({ ...search, topK: 50, minScore: 0.75 })).toBeNull()
    expect(knowledgeProblem({ ...search, topK: '{{ input.k }}' })).toBeNull()
    expect(keys({ ...search, query: ' ' })).toEqual(['query'])
    expect(keys({ ...search, topK: 0 })).toEqual(['topK'])
    expect(keys({ ...search, topK: 51 })).toEqual(['topK'])
    expect(keys({ ...search, topK: 2.5 })).toEqual(['topK'])
    expect(keys({ ...search, minScore: 1.1 })).toEqual(['minScore'])
    expect(knowledgeProblem({ ...search, topK: 51 }).values).toEqual({ max: 50 })
  })

  it('checks an add: a name and either text or a file', () => {
    const add = { operation: 'add', knowledgeBase: 'kb', documentName: '{{ input.name }}' }

    expect(knowledgeProblem({ ...add, text: 'Hello' })).toBeNull()
    expect(knowledgeProblem({ ...add, file: 'milvaion://p/uploads/0193a0b0-0000-7000-8000-000000000002/a.pdf' })).toBeNull()
    expect(keys({ ...add, text: '' })).toEqual(['content'])
    expect(keys({ ...add, text: 'a', file: '{{ steps.dl.result.ref }}' })).toEqual(['bothContents'])
    expect(keys({ ...add, documentName: '', text: 'a' })).toEqual(['documentName'])
  })

  it('checks a delete', () => {
    expect(knowledgeProblem({ operation: 'delete', knowledgeBase: 'kb', documentName: 'faq.md' })).toBeNull()
    expect(keys({ operation: 'delete', knowledgeBase: 'kb' })).toEqual(['documentName'])
  })

  it('reports the first problem on the step', () => {
    const step = { tempId: 's1', key: 'kb', stepName: 'Search', nodeType: KNOWLEDGE_NODE_TYPE, config: { operation: 'search', knowledgeBase: '' } }
    const form = { name: 'w', scheduleInputText: '', maxConcurrentRuns: '', deadlineSeconds: '' }
    const messages = findSaveErrors({ form, steps: [step], edges: [], schemaText: '' }).map(e => e.message)

    expect(messages).toContain("Step 'Search': choose a knowledge base.")
  })

  it('keeps the base when the operation changes and drops the rest', () => {
    const add = switchKnowledgeOperation({ operation: 'search', knowledgeBase: 'kb', query: 'q', topK: 3 }, 'add')

    expect(add).toEqual({ operation: 'add', knowledgeBase: 'kb', documentName: '', text: '', replace: true })
    expect(switchKnowledgeOperation(add, 'delete')).toEqual({ operation: 'delete', knowledgeBase: 'kb', documentName: '' })
    expect(switchKnowledgeOperation(add, 'search')).toEqual({ operation: 'search', knowledgeBase: 'kb', query: '', topK: 5 })
    expect(knowledgeOperationOf({})).toBe('search')
  })

  it('tells where an added document comes from', () => {
    expect(knowledgeSourceOf({ text: '' })).toBe('text')
    expect(knowledgeSourceOf({ file: 'milvaion://p/uploads/0193a0b0-0000-7000-8000-000000000002/a.pdf' })).toBe('upload')
    expect(knowledgeSourceOf({ file: '{{ steps.dl.result.ref }}' })).toBe('expression')
    expect(switchKnowledgeSource({ operation: 'add', text: 'x' }, 'file')).toEqual({ operation: 'add', file: '' })
    expect(switchKnowledgeSource({ operation: 'add', file: 'f' }, 'text')).toEqual({ operation: 'add', text: '' })
  })

  it('sums the node up and names what later steps read', () => {
    expect(knowledgeSummary({ operation: 'search', knowledgeBase: 'manuals', query: 'reset' })).toBe('search manuals: reset')
    expect(knowledgeSummary({ operation: 'delete', knowledgeBase: 'manuals' })).toBe('delete manuals')
    expect(knowledgeSummary({ knowledgeBase: '' })).toBeNull()
    expect(knowledgeExpression('kb', 'search')).toBe('{{ steps.kb.result.context }}')
    expect(knowledgeExpression('kb', 'add')).toBe('{{ steps.kb.result.documentId }}')
    expect(knowledgeExpression('kb', 'delete')).toBe('{{ steps.kb.result.deleted }}')
  })
})

describe('what the API also accepts', () => {
  it('reads the operation with case and spaces ignored', () => {
    expect(knowledgeOperationOf({ operation: 'Search' })).toBe('search')
    expect(knowledgeOperationOf({ operation: ' ADD ' })).toBe('add')
    expect(knowledgeProblems({ operation: 'Search', knowledgeBase: 'faq', query: 'x' })).toEqual([])
    expect(knowledgeProblem({ operation: 'Upsert', knowledgeBase: 'faq' })?.key).toBe('operation')
  })

  it('refuses a topK that is not whole', () => {
    expect(knowledgeProblem({ operation: 'search', knowledgeBase: 'faq', query: 'x', topK: 2.5 })?.key).toBe('topK')
  })

  it('finds a base by its id or by its name, case ignored', () => {
    const bases = [{ id: '0193A0B0-0000-7000-8000-000000000001', name: 'Manuals' }, { id: '0193a0b0-0000-7000-8000-000000000002', name: 'faq' }]

    expect(findKnowledgeBase(bases, '0193a0b0-0000-7000-8000-000000000001')?.name).toBe('Manuals')
    expect(findKnowledgeBase(bases, ' manuals ')?.name).toBe('Manuals')
    expect(findKnowledgeBase(bases, 'FAQ')?.id).toBe('0193a0b0-0000-7000-8000-000000000002')
    expect(findKnowledgeBase(bases, 'other')).toBeNull()
    expect(findKnowledgeBase(bases, '')).toBeNull()
  })
})
