import { afterEach, describe, expect, it } from 'vitest'
import { apiPublicUrl, apiRoot, configuredApiUrl } from './runtimeConfig'
import { webhookUrl } from '../pages/Workflows/webhookTrigger'

// The tests run in node: a window with the dashboard's address stands in for the browser's.
globalThis.window ??= { location: { origin: 'https://m.example.com' } }

afterEach(() => { delete window.__MILVAION_CONFIG__ })

describe('runtimeConfig', () => {
  it('uses the dashboard address when no API address is configured', () => {
    window.__MILVAION_CONFIG__ = { basePath: '/milvaion' }
    expect(configuredApiUrl()).toBe('')
    expect(apiRoot()).toBe(`${window.location.origin}/milvaion`)
  })

  it('uses the configured API address without its trailing slash', () => {
    window.__MILVAION_CONFIG__ = { basePath: '', apiUrl: 'https://api.example.com/core/' }
    expect(apiRoot()).toBe('https://api.example.com/core')
  })

  it('ignores an API address that is not absolute', () => {
    window.__MILVAION_CONFIG__ = { apiUrl: 'api.example.com' }
    expect(configuredApiUrl()).toBe('')
  })

  it('builds public addresses of API paths', () => {
    expect(apiPublicUrl('/hooks/abc', 'https://api.example.com/core')).toBe('https://api.example.com/core/hooks/abc')
    expect(apiPublicUrl('/core/hooks/abc', 'https://api.example.com/core')).toBe('https://api.example.com/core/hooks/abc')
    expect(apiPublicUrl('hooks/abc', 'https://api.example.com')).toBe('https://api.example.com/hooks/abc')
    expect(apiPublicUrl('https://x.example.com/h', 'https://api.example.com')).toBe('https://x.example.com/h')
  })

  it('puts webhooks on the API address when the dashboard is hosted apart', () => {
    window.__MILVAION_CONFIG__ = { basePath: '/ui', apiUrl: 'https://api.example.com' }
    expect(webhookUrl('/hooks/abc')).toBe('https://api.example.com/hooks/abc')
    expect(webhookUrl('/hooks/abc', 'https://m.example.com', '')).toBe('https://m.example.com/hooks/abc')
  })
})
