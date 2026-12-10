import { useTranslation } from 'react-i18next'
import { describeCron, formatDateTimeIntl, formatList } from '../../i18n/format'
import { MISSED_RUN_POLICIES } from '../../utils/timeZones'

/**
 * The live summary beside the job form: what the job will be once saved, read straight from
 * the form state. Empty optional values show the default the form's own hints name.
 */
export default function JobFormSummary({ formData, scheduleType, selectedWorker, calendars, executeAtIso }) {
  const { t } = useTranslation('jobForm2')

  const notSet = <span className="jf-muted">{t('summary.notSet')}</span>

  let schedule = notSet
  if (scheduleType === 'cron') {
    if (formData.cronExpression) {
      try {
        schedule = describeCron(formData.cronExpression)
      } catch {
        schedule = <span className="jf-mono">{formData.cronExpression}</span>
      }
    }
  } else {
    if (executeAtIso) schedule = formatDateTimeIntl(executeAtIso)
  }

  const workerName = selectedWorker?.displayName || formData.workerId
  const auto = formData.autoDisableSettings || {}
  const calendarNames = calendars
    .filter(calendar => formData.exclusionCalendarIds.includes(calendar.id))
    .map(calendar => calendar.name)
  const missedRun = MISSED_RUN_POLICIES.find(p => p.value === parseInt(formData.missedRunPolicy))
  const priority = parseInt(formData.priority) || 0

  const rows = []
  const add = (label, value) => rows.push({ label, value })

  add(t('summary.status'), (
    <span className={`jf-badge ${formData.isActive ? 'is-good' : ''}`}>
      <span className="jf-dot" />
      {formData.isActive ? t('common:values.active') : t('common:values.inactive')}
    </span>
  ))
  add(t('summary.worker'), workerName || notSet)
  add(t('summary.jobType'), formData.selectedJobName ? <span className="jf-mono">{formData.selectedJobName}</span> : notSet)
  add(t('summary.schedule'), schedule)

  if (scheduleType === 'cron') add(t('summary.timeZone'), formData.timeZoneId || 'UTC')

  add(t('summary.timeout'), formData.executionTimeoutSeconds
    ? t('summary.seconds', { value: formData.executionTimeoutSeconds })
    : <span className="jf-muted">{t('summary.workerDefault')}</span>)
  add(t('summary.zombie'), formData.zombieTimeoutMinutes
    ? t('summary.minutes', { value: formData.zombieTimeoutMinutes })
    : <span className="jf-muted">{t('summary.defaultValue', { value: t('summary.minutes', { value: 10 }) })}</span>)
  add(t('summary.concurrency'), parseInt(formData.concurrentExecutionPolicy) === 1 ? t('jobs:policy.queue') : t('jobs:policy.skip'))
  add(t('summary.priority'), String(priority))

  if (scheduleType === 'cron' && missedRun) {
    add(t('summary.missedRuns'), missedRun.value === 2
      ? `${missedRun.label} (${formData.maxCatchUpRuns || 10})`
      : missedRun.label)
  }

  add(t('summary.calendars'), calendarNames.length > 0 ? formatList(calendarNames) : <span className="jf-muted">{t('summary.none')}</span>)
  add(t('summary.autoDisable'), !auto.enabled
    ? <span className="jf-muted">{t('summary.off')}</span>
    : t('jobView:reliability.autoDisable', { threshold: auto.threshold || 5, minutes: auto.failureWindowMinutes || 60 }))
  add(t('summary.tags'), formData.tags.length > 0
    ? <span className="jf-tags">{formData.tags.map(tag => <span key={tag} className="jf-tag">{tag}</span>)}</span>
    : <span className="jf-muted">{t('summary.none')}</span>)

  return (
    <div className="jf-card">
      <div className="jf-card-h"><h3>{t('summary.title')}</h3></div>
      <div className="jf-card-b">
        <dl className="jf-kv">
          {rows.map(({ label, value }) => (
            <div key={label} className="jf-kv-row">
              <dt>{label}</dt>
              <dd>{value}</dd>
            </div>
          ))}
        </dl>
      </div>
    </div>
  )
}
