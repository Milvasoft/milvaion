import { describe, it, expect } from 'vitest'
import { NAV_ITEMS } from '../navItems'
import { visibleSettingsGroups } from '../../pages/Settings/settingsSections'
import { RECORD_TYPES, buildSections, flattenSections, isSearchable, pageItems, recordItem, recordsFromResponse } from './paletteModel'

const translate = (key) => `t(${key})`

describe('isSearchable', () => {
  it('needs two characters', () => {
    expect(isSearchable('a')).toBe(false)
    expect(isSearchable(' ab ')).toBe(true)
    expect(isSearchable(null)).toBe(false)
  })
})

describe('recordsFromResponse', () => {
  it('reads the data of the response envelope', () => {
    const response = { isSuccess: true, data: [
      { type: 'job', id: 'a1', name: 'Nightly', subtitle: 'ReportJob', url: '/jobs/a1' },
      { type: 'trigger', id: 5, name: 'Hook', subtitle: null, url: '/workflows/9?tab=triggers' },
    ] }
    expect(recordsFromResponse(response)).toEqual([
      { type: 'job', id: 'a1', name: 'Nightly', subtitle: 'ReportJob', url: '/jobs/a1' },
      { type: 'trigger', id: '5', name: 'Hook', subtitle: '', url: '/workflows/9?tab=triggers' },
    ])
  })

  it('drops unknown kinds and addresses outside the panel', () => {
    const response = { data: [
      { type: 'secret', id: '1', name: 'x', url: '/secrets/1' },
      { type: 'job', id: '2', name: 'x', url: 'https://example.com' },
      { type: 'job', name: 'no id', url: '/jobs/' },
      null,
    ] }
    expect(recordsFromResponse(response)).toEqual([])
  })

  it('answers an empty list for anything else', () => {
    expect(recordsFromResponse(undefined)).toEqual([])
    expect(recordsFromResponse({ data: null })).toEqual([])
    expect(recordsFromResponse({ data: { data: [{ type: 'worker', id: 'w', name: 'W', url: '/workers/w' }] } })).toHaveLength(1)
  })

  it('knows an icon for every kind the API returns', () => {
    for (const type of ['job', 'workflow', 'worker', 'trigger', 'aiConnection', 'connector', 'knowledgeBase']) expect(RECORD_TYPES[type].icon).toBeTruthy()
  })
})

describe('pageItems', () => {
  it('lists the menu pages, the pages of a group under its name, and the settings sections', () => {
    const groups = visibleSettingsGroups(() => true)
    const items = pageItems({ navItems: NAV_ITEMS, settingsGroups: groups, showSettings: true, translate })
    const urls = items.map(i => i.url)

    expect(urls).toContain('/dashboard')
    expect(urls).toContain('/ai-usage')
    expect(urls).toContain('/settings')
    expect(urls).toContain('/settings/ai-connections')
    expect(items.find(i => i.url === '/ai-usage').subtitle).toBe('t(nav.ai)')
    expect(new Set(urls).size).toBe(urls.length)
  })

  it('leaves out the settings the user may not open', () => {
    const groups = visibleSettingsGroups(permission => permission === 'SecretManagement.List')
    const urls = pageItems({ navItems: [], settingsGroups: groups, showSettings: true, translate }).map(i => i.url)
    expect(urls).toEqual(['/settings', '/settings/secrets'])
    expect(pageItems({ navItems: [], settingsGroups: [], showSettings: false, translate })).toEqual([])
  })
})

describe('buildSections', () => {
  const page = (label) => ({ key: `page:${label}`, kind: 'page', label })
  const action = (label) => ({ key: `action:${label}`, kind: 'action', label })
  const recent = [recordItem({ type: 'job', id: '1', name: 'Nightly', url: '/jobs/1' }, 'recent', 'Job')]

  it('shows recent records, actions and pages while the box is empty', () => {
    const sections = buildSections({ query: '', recent, pages: [page('Jobs')], actions: [action('New job')] })
    expect(sections.map(s => s.id)).toEqual(['recent', 'actions', 'pages'])
  })

  it('shows the records found and the matching pages and actions while typing', () => {
    const records = [recordItem({ type: 'workflow', id: '2', name: 'Billing', url: '/workflows/2' }, 'records', 'Workflow')]
    const sections = buildSections({ query: 'work', recent, records, pages: [page('Workers'), page('Jobs')], actions: [action('New workflow')] })
    expect(sections.map(s => s.id)).toEqual(['records', 'actions', 'pages'])
    expect(sections.find(s => s.id === 'pages').items.map(i => i.label)).toEqual(['Workers'])
  })

  it('leaves out empty groups and matches Turkish labels without diacritics', () => {
    const sections = buildSections({ query: 'is akis', pages: [page('İş akışları'), page('Pano')] })
    expect(sections).toEqual([{ id: 'pages', items: [page('İş akışları')] }])
    expect(buildSections({ query: 'zzz', pages: [page('Pano')] })).toEqual([])
  })

  it('flattens in order', () => {
    const sections = buildSections({ query: '', recent, actions: [action('A')], pages: [page('P')] })
    expect(flattenSections(sections).map(i => i.kind)).toEqual(['record', 'action', 'page'])
  })
})
