import { beforeEach, describe, expect, it } from 'vitest'
import { applyMyProjects, currentProjectPermissions, currentProjectSlug, landingPathAfterSwitch, resetProjects, selectProject, shouldShowSwitcher } from './projectState'
import { userCan } from '../utils/permissions'
import { slugFromName } from '../pages/Projects/projectFormat'

const store = new Map()

globalThis.localStorage = {
  getItem: (key) => (store.has(key) ? store.get(key) : null),
  setItem: (key, value) => store.set(key, String(value)),
  removeItem: (key) => store.delete(key),
}

const mine = (overrides = {}) => ({
  enabled: true,
  currentSlug: 'default',
  projects: [
    { slug: 'default', name: 'Default', permissions: ['ScheduledJobManagement.List', 'UserManagement.List'] },
    { slug: 'retail', name: 'Retail', permissions: ['ScheduledJobManagement.List'] },
  ],
  ...overrides,
})

describe('project state', () => {
  beforeEach(() => {
    store.clear()
    resetProjects()
  })

  it('keeps the remembered project when the user can still work in it', () => {
    store.set('milvaion.project', 'retail')

    applyMyProjects(mine())

    expect(currentProjectSlug()).toBe('retail')
  })

  it('falls back to Default when the remembered project is gone', () => {
    store.set('milvaion.project', 'archived-long-ago')

    applyMyProjects(mine())

    expect(currentProjectSlug()).toBe('default')
    expect(store.get('milvaion.project')).toBe('default')
  })

  it('names no project while projects are off', () => {
    store.set('milvaion.project', 'retail')

    applyMyProjects(mine({ enabled: false, projects: [{ slug: 'default', name: 'Default', permissions: [] }] }))

    expect(currentProjectSlug()).toBeNull()
    expect(shouldShowSwitcher()).toBe(false)
  })

  it('shows the switcher only with more than one project', () => {
    applyMyProjects(mine())
    expect(shouldShowSwitcher()).toBe(true)

    applyMyProjects(mine({ projects: [mine().projects[0]] }))
    expect(shouldShowSwitcher()).toBe(false)
  })

  it('checks permissions in the current project, not in the token', () => {
    applyMyProjects(mine())

    expect(userCan('UserManagement.List')).toBe(true)

    expect(selectProject('retail')).toBe(true)
    expect(userCan('UserManagement.List')).toBe(false)
    expect(userCan('ScheduledJobManagement.List')).toBe(true)
    expect(currentProjectPermissions().size).toBe(1)

    expect(selectProject('nope')).toBe(false)
    expect(currentProjectSlug()).toBe('retail')
  })

  it('lands on the list of the section after a switch', () => {
    expect(landingPathAfterSwitch('/jobs/3fa8/edit')).toBe('/jobs')
    expect(landingPathAfterSwitch('/workflows/1/runs/2')).toBe('/workflows')
    expect(landingPathAfterSwitch('/settings/secrets')).toBe('/settings/secrets')
    expect(landingPathAfterSwitch('/')).toBe('/dashboard')
  })

  it('suggests slugs the server accepts', () => {
    expect(slugFromName('  Retail & E-Commerce (EU) ')).toBe('retail-e-commerce-eu')
    expect(slugFromName('Ödeme Işlemleri')).toBe('odeme-islemleri')
  })
})
