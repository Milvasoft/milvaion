import { describe, expect, it } from 'vitest'
import { DEFAULT_WORKFLOW_VIEW_MODE, parseViewMode, WORKFLOW_VIEW_MODE_KEY } from './workflowViewMode'

describe('workflow view mode', () => {
  it('opens the workspace when nothing is saved', () => {
    expect(DEFAULT_WORKFLOW_VIEW_MODE).toBe('workspace')
    expect(parseViewMode(undefined)).toBe('workspace')
    expect(parseViewMode(null)).toBe('workspace')
  })

  it('keeps a known mode and reads an unknown one as the default', () => {
    expect(parseViewMode('classic')).toBe('classic')
    expect(parseViewMode('workspace')).toBe('workspace')
    expect(parseViewMode('grid')).toBe('workspace')
  })

  it('is stored under a key the API accepts', () => {
    expect(WORKFLOW_VIEW_MODE_KEY).toMatch(/^[A-Za-z0-9._-]+$/)
  })
})
