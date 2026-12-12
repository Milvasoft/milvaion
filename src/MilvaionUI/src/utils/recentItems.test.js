import { describe, it, expect } from 'vitest'
import { RECENT_LIMIT, addRecent, cleanRecent, isPanelPath, parseRecent, readRecent, recentStorageKey, recordRecent } from './recentItems'

const job = (id, name = `Job ${id}`) => ({ type: 'job', id, name, subtitle: 'Type', url: `/jobs/${id}` })

const memoryStorage = () => {
  const data = new Map()
  return { getItem: (k) => (data.has(k) ? data.get(k) : null), setItem: (k, v) => data.set(k, String(v)), data }
}

describe('recentStorageKey', () => {
  it('keeps one list per project', () => {
    expect(recentStorageKey('ops')).toBe('milvaion.recent.ops')
    expect(recentStorageKey(null)).toBe('milvaion.recent.default')
  })
})

describe('isPanelPath', () => {
  it('accepts only paths inside the panel', () => {
    expect(isPanelPath('/jobs/1')).toBe(true)
    expect(isPanelPath('//evil.example')).toBe(false)
    expect(isPanelPath('https://evil.example')).toBe(false)
    expect(isPanelPath('/\\evil')).toBe(false)
    expect(isPanelPath(null)).toBe(false)
  })
})

describe('cleanRecent', () => {
  it('keeps what is needed to open the record again', () => {
    expect(cleanRecent({ ...job('1'), extra: 'x' })).toEqual(job('1'))
    expect(cleanRecent({ type: 'job', id: 7, url: '/jobs/7' })).toEqual({ type: 'job', id: '7', name: '7', subtitle: '', url: '/jobs/7' })
  })

  it('drops entries without a type, an id or a panel path', () => {
    expect(cleanRecent({ id: '1', url: '/jobs/1' })).toBeNull()
    expect(cleanRecent({ type: 'job', url: '/jobs/1' })).toBeNull()
    expect(cleanRecent({ type: 'job', id: '1', url: 'javascript:alert(1)' })).toBeNull()
    expect(cleanRecent('nope')).toBeNull()
  })
})

describe('addRecent', () => {
  it('puts the record first and moves an earlier visit up', () => {
    const list = [job('1'), job('2'), job('3')]
    expect(addRecent(list, job('2', 'Renamed')).map(r => [r.id, r.name])).toEqual([['2', 'Renamed'], ['1', 'Job 1'], ['3', 'Job 3']])
  })

  it('keeps records of other types with the same id', () => {
    const list = addRecent([job('1')], { type: 'workflow', id: '1', name: 'Flow', url: '/workflows/1' })
    expect(list).toHaveLength(2)
  })

  it('keeps at most the limit', () => {
    let list = []
    for (let i = 0; i < 8; i++) list = addRecent(list, job(String(i)))
    expect(list).toHaveLength(RECENT_LIMIT)
    expect(list[0].id).toBe('7')
    expect(list.at(-1).id).toBe('3')
  })

  it('ignores an invalid record and a broken list', () => {
    expect(addRecent([job('1')], { type: 'job' })).toEqual([job('1')])
    expect(addRecent('broken', job('1'))).toEqual([job('1')])
  })
})

describe('parseRecent', () => {
  it('reads a stored list and survives garbage', () => {
    expect(parseRecent(JSON.stringify([job('1'), { bad: true }]))).toEqual([job('1')])
    expect(parseRecent('{not json')).toEqual([])
    expect(parseRecent(JSON.stringify({ a: 1 }))).toEqual([])
    expect(parseRecent(null)).toEqual([])
  })
})

describe('readRecent / recordRecent', () => {
  it('stores per project', () => {
    const storage = memoryStorage()
    recordRecent('a', job('1'), storage)
    recordRecent('b', job('2'), storage)
    recordRecent('a', job('3'), storage)
    expect(readRecent('a', storage).map(r => r.id)).toEqual(['3', '1'])
    expect(readRecent('b', storage).map(r => r.id)).toEqual(['2'])
  })

  it('does not throw when storage fails', () => {
    const failing = { getItem: () => { throw new Error('denied') }, setItem: () => { throw new Error('full') } }
    expect(readRecent('a', failing)).toEqual([])
    expect(recordRecent('a', job('1'), failing)).toEqual([job('1')])
  })
})
