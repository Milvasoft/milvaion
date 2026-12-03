import { describe, expect, it } from 'vitest'
import { configuredChannelRows, configuredTypeLabel, emptyMessage, visibleAlerts } from './configuredChannels'

/** The list as the API returns it on production: Crewhall used, Google Chat enabled but routed by no rule. */
const list = (overrides = {}) => ({
  channels: [],
  isProduction: true,
  configuredChannels: [
    { name: 'Email', enabled: false, sendOnlyInProduction: true, defaultTarget: null, alwaysOn: false, usedByAlerts: [] },
    { name: 'GoogleChat', enabled: true, sendOnlyInProduction: true, defaultTarget: 'alerts', alwaysOn: false, usedByAlerts: [] },
    { name: 'Crewhall', enabled: true, sendOnlyInProduction: false, defaultTarget: 'ops', alwaysOn: false, usedByAlerts: ['JobAutoDisabled', 'WorkerDisconnected'] },
    { name: 'InternalNotification', enabled: true, sendOnlyInProduction: false, defaultTarget: 'Dashboard', alwaysOn: true, usedByAlerts: ['JobAutoDisabled'] },
  ],
  ...overrides,
})

const row = (rows, name) => rows.find(r => r.name === name)

describe('configuration channels', () => {
  it('lists every configuration channel the API returns, in its order', () => {
    const rows = configuredChannelRows(list())

    expect(rows.map(r => r.name)).toEqual(['Email', 'GoogleChat', 'Crewhall', 'InternalNotification'])
    expect(row(rows, 'Crewhall')).toMatchObject({ enabled: true, defaultTarget: 'ops', usedBy: ['JobAutoDisabled', 'WorkerDisconnected'] })
  })

  it('flags an enabled channel no alert rule routes to as not used', () => {
    const rows = configuredChannelRows(list())

    expect(row(rows, 'GoogleChat').unused).toBe(true)
    expect(row(rows, 'Crewhall').unused).toBe(false)
  })

  it('does not flag a disabled channel or the always-on dashboard as not used', () => {
    const rows = configuredChannelRows(list({
      configuredChannels: [
        { name: 'Email', enabled: false, usedByAlerts: [] },
        { name: 'InternalNotification', enabled: true, alwaysOn: true, usedByAlerts: [] },
      ],
    }))

    expect(row(rows, 'Email').unused).toBe(false)
    expect(row(rows, 'InternalNotification').unused).toBe(false)
  })

  it('marks a production-only channel as idle outside production', () => {
    expect(row(configuredChannelRows(list()), 'GoogleChat').idleHere).toBe(false)
    expect(row(configuredChannelRows(list({ isProduction: false })), 'GoogleChat').idleHere).toBe(true)
    expect(row(configuredChannelRows(list({ isProduction: false })), 'Crewhall').idleHere).toBe(false)
  })

  it('returns no rows when the caller is not shown them', () => {
    expect(configuredChannelRows({ channels: [] })).toEqual([])
    expect(configuredChannelRows(null)).toEqual([])
  })

  it('mentions the enabled configuration channels when the panel has none', () => {
    expect(emptyMessage(configuredChannelRows(list()))).toEqual({ key: 'emptyWithConfigured', count: 3 })
    expect(emptyMessage([])).toEqual({ key: 'empty' })
    expect(emptyMessage(configuredChannelRows(list({ configuredChannels: [{ name: 'Slack', enabled: false }] })))).toEqual({ key: 'empty' })
  })

  it('lists a few alerts by name and counts a long list', () => {
    expect(visibleAlerts(['a', 'b', 'c'])).toEqual({ names: ['a', 'b', 'c'], count: null })
    expect(visibleAlerts(['a', 'b', 'c', 'd', 'e'])).toEqual({ names: [], count: 5 })
  })

  it('labels the types with product names or translated keys', () => {
    const t = (key) => `t:${key}`

    expect(configuredTypeLabel('GoogleChat', t)).toBe('Google Chat')
    expect(configuredTypeLabel('Email', t)).toBe('t:configured.types.email')
    expect(configuredTypeLabel('InternalNotification', t)).toBe('t:configured.types.dashboard')
    expect(configuredTypeLabel('Unknown', t)).toBe('Unknown')
  })
})
