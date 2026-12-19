import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { announceDataChange, isChangingTool, onDataChange } from './dataChanges'

describe('data changes', () => {
  beforeEach(() => vi.useFakeTimers())
  afterEach(() => vi.useRealTimers())

  it('tells the listeners once for changes close together, until they stop', () => {
    const listener = vi.fn()
    const stop = onDataChange(listener)

    announceDataChange()
    announceDataChange()
    vi.advanceTimersByTime(300)
    expect(listener).toHaveBeenCalledTimes(1)

    stop()
    announceDataChange()
    vi.advanceTimersByTime(300)
    expect(listener).toHaveBeenCalledTimes(1)
  })

  it('knows the tools that change something', () => {
    expect(['update_app', 'create_job', 'set_kv_entry', 'apply_import', 'trigger_workflow'].every(isChangingTool)).toBe(true)
    expect(['get_app', 'list_jobs', 'search_logs', 'plan_import', 'validate_workflow', undefined].some(isChangingTool)).toBe(false)
  })
})
