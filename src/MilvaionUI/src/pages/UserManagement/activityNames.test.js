import { describe, it, expect } from 'vitest'
import { readFileSync } from 'node:fs'
import { fileURLToPath } from 'node:url'
import { ACTIVITY_NAMES, activityName, activityStyle } from './activityNames'

const enumFile = fileURLToPath(new URL('../../../../Milvaion.Domain/Enums/UserActivity.cs', import.meta.url))

describe('activityNames', () => {
  it('lists the UserActivity values in the order of the enum', () => {
    const source = readFileSync(enumFile, 'utf8')
    const body = source.slice(source.indexOf('enum UserActivity'))
    const names = body.split('\n').map(line => line.trim()).filter(line => /^[A-Z][A-Za-z]+,?$/.test(line)).map(line => line.replace(',', ''))
    expect(ACTIVITY_NAMES).toEqual(names)
  })

  it('reads the number or the name', () => {
    expect(activityName(0)).toBe('CreateUser')
    expect(activityName('Login')).toBe('Login')
    expect(activityName(9999)).toBe('')
  })

  it('styles by the leading verb', () => {
    expect(activityStyle('CreateAuditForwarder')).toBe('activity-create')
    expect(activityStyle('UpdateWorkflow')).toBe('activity-update')
    expect(activityStyle('DeleteUser')).toBe('activity-delete')
    expect(activityStyle('Login')).toBe('activity-neutral')
    expect(activityStyle('TriggerScheduledJob')).toBe('activity-neutral')
    expect(activityStyle('TestAuditForwarder')).toBe('activity-neutral')
    expect(activityStyle(9999)).toBe('activity-neutral')
  })
})
