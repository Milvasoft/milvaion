import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { apiPublicUrl, apiRoot, configuredApiUrl } from './runtimeConfig'
import { webhookUrl } from '../pages/Workflows/webhookTrigger'

// The tests run in node: a window with the dashboard's address stands in for the browser's.
globalThis.window ??= { location: { origin: 'https://m.example.com' } }

// The .env file points at a local API; what is tested here is the value from config.js.
beforeEach(() => { vi.stubEnv('VITE_API_URL', '') })

afterEach(() => {
  delete window.__FULOW_CONFIG__
  vi.unstubAllEnvs()
})

describe('runtimeConfig', () => {
  it('uses the dashboard address when no API address is configured', () => {
    window.__FULOW_CONFIG__ = { basePath: '/fulow' }
    expect(configuredApiUrl()).toBe('')
    expect(apiRoot()).toBe(`${window.location.origin}/fulow`)
  })

  it('uses the configured API address without its trailing slash', () => {
    window.__FULOW_CONFIG__ = { basePath: '', apiUrl: 'https://api.example.com/core/' }
    expect(apiRoot()).toBe('https://api.example.com/core')
  })

  it('ignores an API address that is not absolute', () => {
    window.__FULOW_CONFIG__ = { apiUrl: 'api.example.com' }
    expect(configuredApiUrl()).toBe('')
  })

  it('builds public addresses of API paths', () => {
    expect(apiPublicUrl('/hooks/abc', 'https://api.example.com/core')).toBe('https://api.example.com/core/hooks/abc')
    expect(apiPublicUrl('/core/hooks/abc', 'https://api.example.com/core')).toBe('https://api.example.com/core/hooks/abc')
    expect(apiPublicUrl('hooks/abc', 'https://api.example.com')).toBe('https://api.example.com/hooks/abc')
    expect(apiPublicUrl('https://x.example.com/h', 'https://api.example.com')).toBe('https://x.example.com/h')
  })

  it('puts webhooks on the API address when the dashboard is hosted apart', () => {
    window.__FULOW_CONFIG__ = { basePath: '/ui', apiUrl: 'https://api.example.com' }
    expect(webhookUrl('/hooks/abc')).toBe('https://api.example.com/hooks/abc')
    expect(webhookUrl('/hooks/abc', 'https://m.example.com', '')).toBe('https://m.example.com/hooks/abc')
  })
})
