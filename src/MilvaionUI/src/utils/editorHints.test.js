import { describe, expect, it } from 'vitest'
import { EDITOR_HINT_KEYWORD, editorKindIn, getEditorFields, normalizeEditorHint, parseJobDataObject, setJobDataField } from './editorHints'

const schema = {
  type: 'object',
  properties: {
    connectionName: { type: 'string', enum: ['Main'] },
    query: { type: 'string', description: 'SQL', [EDITOR_HINT_KEYWORD]: { kind: 'sql', dialect: 'PostgreSQL' } },
    prompt: { type: 'string', [EDITOR_HINT_KEYWORD]: { kind: 'markdown' } },
    weird: { type: 'string', [EDITOR_HINT_KEYWORD]: { kind: 'cobol' } },
    content: { type: 'object', [EDITOR_HINT_KEYWORD]: { kind: 'json' } },
  },
  required: ['query'],
}

describe('normalizeEditorHint', () => {
  it('returns null without a hint', () => {
    expect(normalizeEditorHint(undefined)).toBeNull()
    expect(normalizeEditorHint(null)).toBeNull()
  })

  it('lower-cases kind and dialect and accepts a bare string', () => {
    expect(normalizeEditorHint({ kind: 'SQL', dialect: 'MySQL' })).toEqual({ kind: 'sql', dialect: 'mysql', selectable: false })
    expect(normalizeEditorHint('json')).toEqual({ kind: 'json', dialect: '', selectable: false })
  })

  it('knows the script and config languages and keeps the selectable flag', () => {
    expect(normalizeEditorHint({ kind: 'Python' }).kind).toBe('python')
    expect(normalizeEditorHint({ kind: 'yaml' }).kind).toBe('yaml')
    expect(normalizeEditorHint({ kind: 'shell', selectable: true }).selectable).toBe(true)
  })

  it('falls back to text for unknown kinds', () => {
    expect(normalizeEditorHint({ kind: 'cobol' }).kind).toBe('text')
  })
})

describe('getEditorFields', () => {
  it('lists hinted string fields in schema order', () => {
    const fields = getEditorFields(JSON.stringify(schema))

    expect(fields.map(f => f.name)).toEqual(['query', 'prompt', 'weird'])
    expect(fields[0]).toMatchObject({ hint: { kind: 'sql', dialect: 'postgresql' }, description: 'SQL', required: true })
    expect(fields[1].required).toBe(false)
    expect(fields[2].hint.kind).toBe('text')
  })

  it('returns nothing for invalid or empty schemas', () => {
    expect(getEditorFields('{not json')).toEqual([])
    expect(getEditorFields(null)).toEqual([])
    expect(getEditorFields({ type: 'object' })).toEqual([])
  })
})

describe('setJobDataField', () => {
  it('writes into the existing key regardless of casing', () => {
    const next = setJobDataField('{"Query":"select 1"}', 'query', 'select 2')

    expect(JSON.parse(next)).toEqual({ Query: 'select 2' })
  })

  it('adds a missing key', () => {
    expect(JSON.parse(setJobDataField('{}', 'query', 'select 1'))).toEqual({ query: 'select 1' })
  })

  it('returns null when nothing changes or the JSON is not an object', () => {
    expect(setJobDataField('{"query":"a"}', 'query', 'a')).toBeNull()
    expect(setJobDataField('{}', 'query', '')).toBeNull()
    expect(setJobDataField('[1]', 'query', 'a')).toBeNull()
    expect(setJobDataField('{oops', 'query', 'a')).toBeNull()
  })

  it('treats empty job data as an empty object', () => {
    expect(parseJobDataObject('')).toEqual({})
  })
})

describe('editorKindIn', () => {
  const script = normalizeEditorHint({ kind: 'python', selectable: true })

  it('follows the language of the job data for a selectable hint', () => {
    expect(editorKindIn(script, { language: 'CSharp' })).toBe('csharp')
    expect(editorKindIn(script, { Language: 'Node' })).toBe('javascript')
    expect(editorKindIn(script, { language: 'PowerShell' })).toBe('powershell')
    expect(editorKindIn(script, { language: 'Bash' })).toBe('shell')
    expect(editorKindIn(script, { language: 'Sh' })).toBe('shell')
  })

  it('keeps the hint when the language names nothing it knows, or is missing', () => {
    expect(editorKindIn(script, { language: 'Cobol' })).toBe('python')
    expect(editorKindIn(script, {})).toBe('python')
    expect(editorKindIn(script, null)).toBe('python')
  })

  it('ignores the language for a fixed hint', () => {
    expect(editorKindIn(normalizeEditorHint('sql'), { language: 'CSharp' })).toBe('sql')
  })
})
