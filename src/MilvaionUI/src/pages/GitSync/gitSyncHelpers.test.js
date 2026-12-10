import { describe, expect, it } from 'vitest'
import {
  changeTone, emptyConnection, fromConnection, initialSelection, isApplicable, shortCommit,
  splitPlan, statusTone, toConnectionPayload, urlKind, validateConnection,
} from './gitSyncHelpers'

const form = (changes = {}) => ({ ...emptyConnection(), repositoryUrl: 'https://github.com/acme/jobs.git', secretName: 'GIT_TOKEN', ...changes })

describe('gitSyncHelpers', () => {
  it('tells https from ssh URLs', () => {
    expect(urlKind('https://github.com/acme/jobs.git')).toBe('https')
    expect(urlKind('git@github.com:acme/jobs.git')).toBe('ssh')
    expect(urlKind('ssh://git@host:22/acme/jobs.git')).toBe('ssh')
    expect(urlKind('http://github.com/acme/jobs.git')).toBeNull()
    expect(urlKind('file:///tmp/repo')).toBeNull()
    expect(urlKind('')).toBeNull()
  })

  it('validates the connection form', () => {
    expect(validateConnection(form())).toBeNull()
    expect(validateConnection(form({ repositoryUrl: 'nope' }))).toBe('validation.url')
    expect(validateConnection(form({ repositoryUrl: 'https://user:pw@github.com/acme/jobs.git' }))).toBe('validation.url')
    expect(validateConnection(form({ repositoryUrl: 'git@github.com:acme/jobs.git' }))).toBe('validation.tokenNeedsHttps')
    expect(validateConnection(form({ authKind: 'SshKey' }))).toBe('validation.sshNeedsSsh')
    expect(validateConnection(form({ secretName: ' ' }))).toBe('validation.secret')
    expect(validateConnection(form({ authKind: 'None', secretName: '' }))).toBeNull()
    expect(validateConnection(form({ branch: 'a..b' }))).toBe('validation.branch')
    expect(validateConnection(form({ branch: 'has space' }))).toBe('validation.branch')
    expect(validateConnection(form({ path: 'ops/../..' }))).toBe('validation.path')
    expect(validateConnection(form({ path: '.git/hooks' }))).toBe('validation.path')
    expect(validateConnection(form({ scheduledSyncEnabled: true, scheduledSyncIntervalMinutes: 1 }))).toBe('validation.interval')
    expect(validateConnection(form({ scheduledSyncEnabled: true, scheduledSyncIntervalMinutes: 30 }))).toBeNull()
  })

  it('builds the save request', () => {
    expect(toConnectionPayload(form({ branch: ' ', tokenUserName: ' ', path: ' ops ' }))).toMatchObject({
      branch: 'main', path: 'ops', secretName: 'GIT_TOKEN', tokenUserName: null, authKind: 'Token',
    })
    expect(toConnectionPayload(form({ authKind: 'None' })).secretName).toBeNull()
    expect(toConnectionPayload(form({ authKind: 'SshKey', tokenUserName: 'me' })).tokenUserName).toBeNull()
  })

  it('fills the form from a saved connection', () => {
    expect(fromConnection({ repositoryUrl: 'u', secretName: null, path: null })).toMatchObject({ repositoryUrl: 'u', secretName: '', path: '', branch: 'main' })
  })

  it('splits and selects a plan', () => {
    const plan = {
      items: [
        { key: 'job:1', change: 'ChangedInRepository', action: 'Update', selected: true },
        { key: 'job:2', change: 'ChangedInBoth', action: 'Update', selected: false, conflict: true },
        { key: 'job:3', change: 'Unchanged', action: 'None', selected: false },
        { key: 'job:4', change: 'ChangedInMilvaion', action: 'None', selected: true },
      ],
    }

    const { changes, unchanged } = splitPlan(plan)

    expect(changes.map(i => i.key)).toEqual(['job:1', 'job:2', 'job:4'])
    expect(unchanged.map(i => i.key)).toEqual(['job:3'])
    expect([...initialSelection(plan)]).toEqual(['job:1'])
    expect(isApplicable(plan.items[3])).toBe(false)
    expect(splitPlan(null)).toEqual({ changes: [], unchanged: [] })
  })

  it('picks badge tones', () => {
    expect(changeTone({ change: 'ChangedInBoth', conflict: true })).toBe('danger')
    expect(changeTone({ change: 'AddedInRepository' })).toBe('info')
    expect(changeTone({ change: 'DeletedInRepository' })).toBe('warning')
    expect(changeTone({ change: 'ChangedInMilvaion' })).toBe('muted')
    expect(statusTone('Failed')).toBe('danger')
    expect(statusTone('Succeeded')).toBe('success')
    expect(shortCommit('0123456789abcdef')).toBe('0123456789')
    expect(shortCommit(null)).toBe('')
  })
})
