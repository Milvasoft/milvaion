import { describe, expect, it } from 'vitest'
import { diffValueText, isEmptyDiff, summarizeDiff } from './workflowDiff'

describe('a workflow diff', () => {
  it('shows values short, and missing ones as none', () => {
    expect(diffValueText(null).text).toBe('none')
    expect(diffValueText(undefined).text).toBe('none')
    expect(diffValueText(0).text).toBe('0')
    expect(diffValueText('a').text).toBe('a')
    expect(diffValueText({ a: [1] }).text).toBe('{"a":[1]}')

    const long = diffValueText('x'.repeat(500))

    expect(long.text).toHaveLength(160)
    expect(long.full).toHaveLength(500)
  })

  it('knows when there is nothing', () => {
    expect(isEmptyDiff({ settings: [], steps: [], edges: [] })).toBe(true)
    expect(isEmptyDiff(null)).toBe(true)
    expect(isEmptyDiff({ steps: [{ change: 'added' }] })).toBe(false)
  })

  it('is summed up in words', () => {
    expect(summarizeDiff({
      settings: [{ field: 'name' }],
      steps: [{ change: 'changed' }, { change: 'changed' }, { change: 'added' }],
      edges: [{ change: 'removed' }],
    })).toBe('1 setting changed, 2 steps changed, 1 step added, 1 connection removed')
    expect(summarizeDiff({})).toBe('No differences')
  })
})
