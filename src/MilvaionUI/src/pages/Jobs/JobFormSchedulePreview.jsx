import { useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'
import { describeCron, formatDateTimeIntl, formatList, formatRelativeIntl } from '../../i18n/format'
import { getNextOccurrences } from '../../utils/cronBuilder'
import { formatUtcOffset } from '../../utils/timeZones'

const isUtc = (zone) => !zone || zone === 'UTC' || zone === 'Etc/UTC'

/**
 * The schedule in plain words under the schedule fields: the cron expression described, the
 * next few runs and what the chosen exclusion calendars do to them. For a one-time job, the
 * moment it runs.
 *
 * getNextOccurrences reads an expression in UTC, so runs are only listed for a UTC schedule;
 * for another zone the job page shows the server's next run once the job is saved.
 */
export default function JobFormSchedulePreview({ scheduleType, cronExpression, timeZoneId, executeAtIso, calendarNames }) {
  const { t } = useTranslation('jobForm2')

  if (scheduleType !== 'cron') {
    return (
      <div className="jf-callout">
        <Icon name="event" size={16} />
        <div>
          {executeAtIso
            ? t('schedule.onceAt', { date: formatDateTimeIntl(executeAtIso, { dateStyle: 'full', timeStyle: 'short' }), relative: formatRelativeIntl(executeAtIso) })
            : t('schedule.pickTime')}
        </div>
      </div>
    )
  }

  if (!cronExpression) {
    return (
      <div className="jf-callout">
        <Icon name="schedule" size={16} />
        <div>{t('schedule.enterCron')}</div>
      </div>
    )
  }

  let description = null
  try {
    description = describeCron(cronExpression)
  } catch {
    description = null
  }

  if (!description) {
    return (
      <div className="jf-callout is-bad">
        <Icon name="error" size={16} />
        <div>{t('schedule.invalidCron')}</div>
      </div>
    )
  }

  const zone = timeZoneId || 'UTC'
  const offset = formatUtcOffset(zone)
  const nextRuns = isUtc(zone) ? getNextOccurrences(cronExpression, 4) : []

  return (
    <div className="jf-callout">
      <Icon name="schedule" size={16} />
      <div className="jf-callout-body">
        <div>
          <b>{description}</b>
          <span className="jf-muted"> · <span className="jf-mono">{cronExpression}</span> · {zone}{offset ? ` (${offset})` : ''}</span>
        </div>

        {isUtc(zone) ? (
          nextRuns.length > 0 ? (
            <>
              <div className="jf-sub">{t('schedule.nextRuns')}</div>
              <div className="jf-next">
                {nextRuns.map(at => (
                  <span key={at.getTime()} className="jf-next-item">
                    {formatDateTimeIntl(at, { weekday: 'short', day: 'numeric', month: 'short' })}
                    <b className="jf-mono">{formatDateTimeIntl(at, { timeStyle: 'short' })}</b>
                  </span>
                ))}
              </div>
            </>
          ) : (
            <div className="jf-muted">{t('schedule.noNextRuns')}</div>
          )
        ) : (
          <div className="jf-muted">{t('schedule.zoneNoPreview', { zone })}</div>
        )}

        {calendarNames.length > 0 && (
          <div className="jf-muted">
            <Icon name="event_busy" size={13} /> {t('schedule.calendarsSkip', { count: calendarNames.length, names: formatList(calendarNames) })}
          </div>
        )}
      </div>
    </div>
  )
}
