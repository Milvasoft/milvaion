import { describe, expect, it } from 'vitest'
import {
  ACCEPT, documentNameFromFile, documentStatusKey, emptyKnowledgeBaseForm, isProcessing, knowledgeBaseForm,
  knowledgeBaseFormProblem, knowledgeBasePayload, needsPolling, scoreText,
} from './knowledgeBases'

const valid = { ...emptyKnowledgeBaseForm(), name: 'manuals', connectionName: 'openai', embeddingModel: 'text-embedding-3-small' }

describe('knowledge base form', () => {
  it('starts with the default chunking', () => {
    expect(emptyKnowledgeBaseForm()).toMatchObject({ chunkSize: '1000', chunkOverlap: '150', dimensions: '' })
  })

  it('accepts a complete form', () => {
    expect(knowledgeBaseFormProblem(valid)).toBeNull()
    expect(knowledgeBaseFormProblem({ ...valid, dimensions: '1536' })).toBeNull()
  })

  it.each([
    ['a bad name', { name: 'has space' }, 'name'],
    ['no connection', { connectionName: ' ' }, 'connection'],
    ['no model', { embeddingModel: '' }, 'embeddingModel'],
    ['zero dimensions', { dimensions: '0' }, 'dimensions'],
    ['fractional dimensions', { dimensions: '1.5' }, 'dimensions'],
    ['tiny chunks', { chunkSize: '10' }, 'chunkSize'],
    ['an overlap as large as a chunk', { chunkOverlap: '1000' }, 'chunkOverlap'],
    ['a negative overlap', { chunkOverlap: '-1' }, 'chunkOverlap'],
  ])('refuses %s', (_name, change, expected) => {
    expect(knowledgeBaseFormProblem({ ...valid, ...change })).toBe(expected)
  })

  it('does not check the name of an existing base', () => {
    expect(knowledgeBaseFormProblem({ ...valid, name: '' }, { isNew: false })).toBeNull()
  })

  it('makes the body the API takes', () => {
    expect(knowledgeBasePayload({ ...valid, description: ' ', dimensions: '' })).toEqual({
      name: 'manuals', description: null, connectionName: 'openai', embeddingModel: 'text-embedding-3-small',
      dimensions: null, chunkSize: 1000, chunkOverlap: 150,
    })
    expect(knowledgeBasePayload({ ...valid, dimensions: '512' }).dimensions).toBe(512)
  })

  it('reads an existing base into the form and back', () => {
    const base = { name: 'm', description: 'd', connectionName: 'c', embeddingModel: 'e', dimensions: 256, chunkSize: 800, chunkOverlap: 100 }

    expect(knowledgeBasePayload(knowledgeBaseForm(base))).toEqual(base)
  })
})

describe('documents', () => {
  it('names the states, by number or name', () => {
    expect([0, 1, 2, 3].map(documentStatusKey)).toEqual(['pending', 'processing', 'ready', 'failed'])
    expect(documentStatusKey('Ready')).toBe('ready')
    expect(documentStatusKey(9)).toBe('pending')
  })

  it('polls only while a document is pending or processing', () => {
    expect(isProcessing({ status: 1 })).toBe(true)
    expect(needsPolling([{ status: 2 }, { status: 3 }])).toBe(false)
    expect(needsPolling([{ status: 2 }, { status: 0 }])).toBe(true)
    expect(needsPolling(null)).toBe(false)
  })

  it('accepts the document files', () => {
    expect(ACCEPT.split(',')).toEqual(expect.arrayContaining(['.pdf', '.docx', '.md', '.xlsx']))
  })

  it('names a document after its file', () => {
    expect(documentNameFromFile('folder/guide.pdf')).toBe('guide.pdf')
    expect(documentNameFromFile(undefined)).toBe('')
  })

  it('shows a score as a percentage', () => {
    expect(scoreText(0.8234)).toBe('82%')
    expect(scoreText(1.5)).toBe('100%')
    expect(scoreText(null)).toBe('0%')
  })
})
