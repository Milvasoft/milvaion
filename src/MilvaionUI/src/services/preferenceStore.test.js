import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'

function memoryStorage() {
  const items = new Map()
  return {
    getItem: (key) => (items.has(key) ? items.get(key) : null),
    setItem: (key, value) => items.set(key, String(value)),
    removeItem: (key) => items.delete(key),
    clear: () => items.clear(),
  }
}

const localStorage = memoryStorage()
vi.stubGlobal('window', { localStorage, addEventListener: () => {} })

vi.mock('./api', () => ({ default: { get: vi.fn(), patch: vi.fn() } }))
vi.mock('./authService', () => ({ default: { getCurrentUser: vi.fn() } }))

const { default: api } = await import('./api')
const { default: authService } = await import('./authService')
const store = await import('./preferenceStore')

describe('preference store', () => {
  beforeEach(() => {
    vi.useFakeTimers()
    localStorage.clear()
    store.resetPreferenceStore()
    authService.getCurrentUser.mockReturnValue({ id: 7 })
    api.get.mockReset()
    api.patch.mockReset().mockResolvedValue({})
  })

  afterEach(() => {
    vi.useRealTimers()
  })

  it('answers from the cache before the API, then from the API', async () => {
    localStorage.setItem('milvaion.preferences.7', JSON.stringify({ workflowView: 'classic' }))
    api.get.mockResolvedValue({ data: { workflowView: 'workspace', other: 1 } })

    expect(store.getPreference('workflowView', 'x')).toBe('classic')

    await store.loadPreferences()

    expect(store.getPreference('workflowView', 'x')).toBe('workspace')
    expect(store.getPreference('missing', 'fallback')).toBe('fallback')
  })

  it('asks the API once per user', async () => {
    api.get.mockResolvedValue({ data: {} })

    await Promise.all([store.loadPreferences(), store.loadPreferences()])
    await store.loadPreferences()

    expect(api.get).toHaveBeenCalledTimes(1)
  })

  it('sends only the changed keys, together, after a short delay', async () => {
    store.setPreference('a', 1)
    store.setPreference('b', null)

    expect(store.getPreference('a')).toBe(1)
    expect(api.patch).not.toHaveBeenCalled()

    await vi.runAllTimersAsync()

    expect(api.patch).toHaveBeenCalledTimes(1)
    expect(api.patch).toHaveBeenCalledWith('/account/preferences', { changes: { a: 1, b: null } })
    expect(JSON.parse(localStorage.getItem('milvaion.preferences.7'))).toEqual({ a: 1 })
  })

  it('keeps a change made before the API answered', async () => {
    let answer
    api.get.mockReturnValue(new Promise((resolve) => { answer = resolve }))

    const loading = store.loadPreferences()
    store.setPreference('workflowView', 'classic')
    answer({ data: { workflowView: 'workspace' } })
    await loading

    expect(store.getPreference('workflowView')).toBe('classic')
  })

  it('keeps users apart', async () => {
    store.setPreference('theme', 'dark')
    authService.getCurrentUser.mockReturnValue({ id: 8 })

    expect(store.getPreference('theme', 'light')).toBe('light')
  })

  it('moves a classic choice from the old storage key to the API once', async () => {
    localStorage.setItem('milvaion.workflowViewMode.7', 'classic')
    api.get.mockResolvedValue({ data: {} })

    await store.loadPreferences()
    await vi.runAllTimersAsync()

    expect(store.getPreference('workflowView')).toBe('classic')
    expect(api.patch).toHaveBeenCalledWith('/account/preferences', { changes: { workflowView: 'classic' } })
    expect(localStorage.getItem('milvaion.workflowViewMode.7')).toBeNull()
  })

  it('sends a failed change again with the next one', async () => {
    api.patch.mockRejectedValueOnce(new Error('offline'))

    store.setPreference('a', 1)
    await vi.runAllTimersAsync()
    store.setPreference('b', 2)
    await vi.runAllTimersAsync()

    expect(api.patch).toHaveBeenLastCalledWith('/account/preferences', { changes: { a: 1, b: 2 } })
  })
})

describe('preference store legacy theme', () => {
  beforeEach(() => {
    vi.useFakeTimers()
    localStorage.clear()
    store.resetPreferenceStore()
    authService.getCurrentUser.mockReturnValue({ id: 9 })
    api.get.mockReset().mockResolvedValue({ data: {} })
    api.patch.mockReset().mockResolvedValue({})
  })

  afterEach(() => vi.useRealTimers())

  it('moves a chosen theme to the API and keeps the device key', async () => {
    localStorage.setItem('milvaion-theme', 'dark')

    await store.loadPreferences()
    await vi.runAllTimersAsync()

    expect(store.getPreference('theme')).toBe('dark')
    expect(localStorage.getItem('milvaion-theme')).toBe('dark')
  })

  it('does not store the system theme', async () => {
    localStorage.setItem('milvaion-theme', 'system')

    await store.loadPreferences()
    await vi.runAllTimersAsync()

    expect(store.getPreference('theme')).toBeUndefined()
    expect(api.patch).not.toHaveBeenCalled()
  })
})
