/*
 * Pure helpers behind the job form's section navigator and save bar. They only read the form
 * state; every rule here mirrors a check the form already makes (required attributes, the
 * min/max of the number inputs, the JSON parse before saving), so the navigator can point at
 * the section the browser or the save would stop on.
 */

export const SECTION_IDS = ['basic', 'worker', 'jobData', 'schedule', 'reliability', 'autoDisable']

export function isValidJson(text) {
  try {
    JSON.parse(text)
    return true
  } catch {
    return false
  }
}

/** True for an empty optional number, or a whole number between min and max (the inputs' own limits). */
export function isWithin(value, min, max) {
  if (value === '' || value === null || value === undefined) return true

  const number = Number(value)

  return Number.isInteger(number) && number >= min && number <= max
}

/**
 * The state of each section: 'done' (its required fields are filled), 'todo' (a required field
 * is empty), 'error' (a value the save or the browser would reject) or 'optional' (nothing
 * required, nothing wrong).
 */
export function sectionStatuses({ formData, scheduleType, isExternalJob, cronValid }) {
  const auto = formData.autoDisableSettings || {}

  const basic = formData.displayName?.trim() ? 'done' : 'todo'

  const worker = isExternalJob || (formData.workerId && formData.selectedJobName) ? 'done' : 'todo'

  const jobData = isValidJson(formData.jobData) ? 'done' : 'error'

  let schedule
  if (isExternalJob) schedule = 'done'
  else if (scheduleType === 'cron') schedule = !formData.cronExpression ? 'todo' : cronValid ? 'done' : 'error'
  else schedule = formData.executeAt ? 'done' : 'todo'

  const reliabilityOk = isWithin(formData.executionTimeoutSeconds, 1, 86400)
    && isWithin(formData.zombieTimeoutMinutes, 1, 1440)
    && !(scheduleType === 'cron' && parseInt(formData.missedRunPolicy) === 2 && !isWithin(formData.maxCatchUpRuns, 1, 100))

  const autoDisableOk = !auto.enabled
    || (isWithin(auto.threshold, 1, 100) && isWithin(auto.failureWindowMinutes, 1, 10080))

  return {
    basic,
    worker,
    jobData,
    schedule,
    reliability: reliabilityOk ? 'optional' : 'error',
    autoDisable: autoDisableOk ? 'optional' : 'error',
  }
}

/** Top-level form fields whose value differs from the saved one, in form order. */
export function changedFields(pristineJson, formData) {
  if (!pristineJson) return []

  let pristine
  try {
    pristine = JSON.parse(pristineJson)
  } catch {
    return []
  }

  return Object.keys(formData).filter(key => JSON.stringify(formData[key]) !== JSON.stringify(pristine[key]))
}
