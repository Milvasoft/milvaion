import { describe, expect, it } from 'vitest'
import { SUBJECT_TYPES, isSubject, subjectSections } from './assistantSubject'

describe('assistant subjects', () => {
  it('splits the text into its sections and lays out JSON', () => {
    expect(subjectSections('## report\nFailure rate\n\n## values\n{"a":1}')).toEqual([
      { name: 'report', text: 'Failure rate' },
      { name: 'values', text: '{\n  "a": 1\n}' },
    ])
  })

  it('keeps headings written by a job inside their section', () => {
    expect(subjectSections('## logs\nline\n## Deploy\nnext')).toEqual([{ name: 'logs', text: 'line\n## Deploy\nnext' }])
  })

  it('knows its own types only', () => {
    expect(isSubject(SUBJECT_TYPES.report)).toBe(true)
    expect(isSubject('text/plain')).toBe(false)
  })
})
