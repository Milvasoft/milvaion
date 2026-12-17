import { describe, it, expect } from 'vitest'
import { changedFields, isWithin, sectionStatuses } from './jobFormSections'

const base = () => ({
  displayName: 'Report',
  workerId: 'w1',
  selectedJobName: 'ReportJob',
  cronExpression: '0 0 6 * * *',
  executeAt: '',
  jobData: '{}',
  missedRunPolicy: 1,
  maxCatchUpRuns: 10,
  executionTimeoutSeconds: '',
  zombieTimeoutMinutes: '',
  autoDisableSettings: { enabled: true, threshold: '', failureWindowMinutes: '' },
})

describe('isWithin', () => {
  it('accepts empty values and whole numbers inside the range', () => {
    expect(isWithin('', 1, 10)).toBe(true)
    expect(isWithin('5', 1, 10)).toBe(true)
    expect(isWithin(10, 1, 10)).toBe(true)
  })

  it('rejects numbers outside the range and fractions', () => {
    expect(isWithin('0', 1, 10)).toBe(false)
    expect(isWithin('11', 1, 10)).toBe(false)
    expect(isWithin('2.5', 1, 10)).toBe(false)
  })
})

describe('sectionStatuses', () => {
  it('marks a filled form done', () => {
    const s = sectionStatuses({ formData: base(), scheduleType: 'cron', isExternalJob: false, cronValid: true })
    expect(s).toEqual({ basic: 'done', worker: 'done', jobData: 'done', schedule: 'done', reliability: 'optional', autoDisable: 'optional' })
  })

  it('flags missing required fields and invalid values', () => {
    const formData = { ...base(), displayName: ' ', selectedJobName: '', jobData: '{', zombieTimeoutMinutes: '5000' }
    const s = sectionStatuses({ formData, scheduleType: 'cron', isExternalJob: false, cronValid: false })
    expect(s.basic).toBe('todo')
    expect(s.worker).toBe('todo')
    expect(s.jobData).toBe('error')
    expect(s.schedule).toBe('error')
    expect(s.reliability).toBe('error')
  })

  it('checks the one-time date and the catch-up limit only where they apply', () => {
    const formData = { ...base(), missedRunPolicy: '2', maxCatchUpRuns: '500' }
    expect(sectionStatuses({ formData, scheduleType: 'once', isExternalJob: false, cronValid: true }).schedule).toBe('todo')
    expect(sectionStatuses({ formData, scheduleType: 'once', isExternalJob: false, cronValid: true }).reliability).toBe('optional')
    expect(sectionStatuses({ formData, scheduleType: 'cron', isExternalJob: false, cronValid: true }).reliability).toBe('error')
  })

  it('ignores auto-disable limits while it is off', () => {
    const formData = { ...base(), autoDisableSettings: { enabled: false, threshold: '0', failureWindowMinutes: '' } }
    expect(sectionStatuses({ formData, scheduleType: 'cron', isExternalJob: false, cronValid: true }).autoDisable).toBe('optional')
  })
})

describe('changedFields', () => {
  it('lists the fields that differ from the saved form', () => {
    const saved = base()
    const now = { ...saved, displayName: 'Other', autoDisableSettings: { ...saved.autoDisableSettings, threshold: '3' } }
    expect(changedFields(JSON.stringify(saved), now)).toEqual(['displayName', 'autoDisableSettings'])
  })

  it('returns nothing without a saved form', () => {
    expect(changedFields(null, base())).toEqual([])
  })
})
