import { describe, expect, it } from 'vitest'
import { allows } from '../../utils/permissions'
import {
  LEGACY_SETTINGS_ROUTES,
  SETTINGS_SECTIONS,
  findSettingsSection,
  settingsPath,
  visibleSettingsGroups,
} from './settingsSections'

/** A token whose role claim holds the given permissions, as the API issues it. */
function tokenWith(...permissions) {
  const payload = btoa(JSON.stringify({ role: permissions })).replace(/=+$/, '')

  return `header.${payload}.signature`
}

const can = (token) => (permission) => allows(token, permission)

describe('settings hub sections', () => {
  it('gives every section a unique id', () => {
    const ids = SETTINGS_SECTIONS.map(section => section.id)

    expect(new Set(ids).size).toBe(ids.length)
  })

  it('shows a super admin every section', () => {
    const groups = visibleSettingsGroups(can(tokenWith('App.SuperAdmin')))

    expect(groups.flatMap(group => group.sections)).toHaveLength(SETTINGS_SECTIONS.length)
  })

  it('shows only the sections a user may list, and drops groups left empty', () => {
    const groups = visibleSettingsGroups(can(tokenWith('UserManagement.List', 'SecretManagement.List', 'ScheduledJobManagement.List')))

    expect(groups.map(group => group.id)).toEqual(['integrations', 'access'])
    expect(groups.flatMap(group => group.sections.map(section => section.id))).toEqual(['secrets', 'users'])
  })

  it('opens the projects section to project managers and to member managers of a project', () => {
    for (const permission of ['ProjectManagement.List', 'ProjectMemberManagement.List']) {
      const ids = visibleSettingsGroups(can(tokenWith(permission))).flatMap(group => group.sections.map(section => section.id))

      expect(ids).toEqual(['projects'])
    }
  })

  it('shows nothing to a user without any settings permission', () => {
    expect(visibleSettingsGroups(can(tokenWith('ScheduledJobManagement.List')))).toEqual([])
  })

  it('puts branding and alert rules behind the permission of the settings endpoint', () => {
    const ids = visibleSettingsGroups(can(tokenWith('SystemAdministration.Detail')))
      .flatMap(group => group.sections.map(section => section.id))

    expect(ids).toEqual(['branding', 'alert-rules'])
  })

  it('resolves the old names under /settings', () => {
    expect(findSettingsSection('notifications')?.id).toBe('alert-rules')
    expect(findSettingsSection('identity-providers')?.id).toBe('single-sign-on')
    expect(findSettingsSection('nope')).toBeNull()
  })

  it('sends every old address to a section that exists', () => {
    for (const [path, id] of Object.entries(LEGACY_SETTINGS_ROUTES)) {
      expect(findSettingsSection(id), path).not.toBeNull()
    }

    expect(settingsPath(LEGACY_SETTINGS_ROUTES['/admin/notification-channels'])).toBe('/settings/notification-channels')
    expect(settingsPath(LEGACY_SETTINGS_ROUTES['/users'])).toBe('/settings/users')
  })
})
