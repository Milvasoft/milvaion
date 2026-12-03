import { describe, it, expect } from 'vitest'
import i18n from '../../i18n'
import {
  isSelectable, toggleSelected, allOnPageSelected, toggleAllOnPage, pruneSelection,
  buildBulkRequest, confirmText, resultText,
} from './bulkActive'

const jobs = [
  { id: 'a', isExternal: false },
  { id: 'b', isExternal: false },
  { id: 'q', isExternal: true },
]

describe('bulk selection', () => {
  it('never selects external jobs', () => {
    expect(isSelectable(jobs[2])).toBe(false)
    expect([...toggleAllOnPage(new Set(), jobs)]).toEqual(['a', 'b'])
  })

  it('toggles one id', () => {
    const one = toggleSelected(new Set(), 'a')
    expect(one.has('a')).toBe(true)
    expect(toggleSelected(one, 'a').size).toBe(0)
  })

  it('select all on the page clears when all are selected', () => {
    const all = toggleAllOnPage(new Set(), jobs)
    expect(allOnPageSelected(all, jobs)).toBe(true)
    expect(toggleAllOnPage(all, jobs).size).toBe(0)
    expect(allOnPageSelected(new Set(), [])).toBe(false)
  })

  it('drops ids that are no longer listed', () => {
    const selected = new Set(['a', 'gone'])
    expect([...pruneSelection(selected, jobs)]).toEqual(['a'])
    const same = new Set(['a'])
    expect(pruneSelection(same, jobs)).toBe(same)
  })
})

describe('bulk request', () => {
  it('sends the selected ids', () => {
    expect(buildBulkRequest({ isActive: false, scope: 'selected', ids: ['a', 'b'] })).toEqual({ isActive: false, jobIds: ['a', 'b'] })
  })

  it('sends all, a tag or a worker', () => {
    expect(buildBulkRequest({ isActive: true, scope: 'all' })).toEqual({ isActive: true, all: true })
    expect(buildBulkRequest({ isActive: false, scope: 'tag', tag: ' billing ' })).toEqual({ isActive: false, tag: 'billing' })
    expect(buildBulkRequest({ isActive: false, scope: 'worker', workerId: 'http-worker-01' })).toEqual({ isActive: false, workerId: 'http-worker-01' })
  })

  it('refuses an empty scope', () => {
    expect(buildBulkRequest({ isActive: false, scope: 'selected', ids: [] })).toBeNull()
    expect(buildBulkRequest({ isActive: false, scope: 'tag', tag: '  ' })).toBeNull()
    expect(buildBulkRequest({ isActive: false, scope: 'nonsense' })).toBeNull()
  })
})

describe('bulk texts', () => {
  it('confirmation names what will change', () => {
    const { key, values } = confirmText({ isActive: false, scope: 'selected', count: 3 })
    expect(i18n.t(key, { ns: 'jobs', ...values })).toContain('3')
    const all = confirmText({ isActive: false, scope: 'all' })
    expect(i18n.exists(all.key, { ns: 'jobs' })).toBe(true)
    for (const scope of ['selected', 'all', 'tag', 'worker'])
      for (const isActive of [true, false])
        expect(i18n.exists(confirmText({ isActive, scope }).key, { ns: 'jobs' })).toBe(true)
  })

  it('result counts the changed, unchanged and external jobs', () => {
    const { key, values } = resultText({ matched: 10, changed: 6, skippedExternal: 1 }, false)
    expect(values).toEqual({ count: 6, unchanged: 3, external: 1 })
    expect(i18n.t(key, { ns: 'jobs', ...values })).toContain('6')
  })
})
