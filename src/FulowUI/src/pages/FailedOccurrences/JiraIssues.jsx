import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'
import { issueTrackerService, ISSUE_STATE } from '../../services/issueTrackerService'
import './JiraIssues.css'

/** A failure's issue as a small link, for the list. */
export function JiraIssueBadge({ issue }) {
  const { t } = useTranslation('executions')

  if (!issue) return null

  if (issue.state === ISSUE_STATE.failed) {
    return <span className="jira-badge jira-badge--failed" title={issue.lastError}><Icon name="error" size={12} /> Jira</span>
  }

  if (!issue.issueKey) return <span className="jira-badge">{t('failed.jira.opening')}</span>

  const closed = issue.state === ISSUE_STATE.closed

  return issue.issueUrl ? (
    <a className={`jira-badge${closed ? ' jira-badge--closed' : ''}`} href={issue.issueUrl} target="_blank" rel="noreferrer" onClick={e => e.stopPropagation()}
      title={closed ? t('failed.jira.closed') : t('failed.jira.openIssue')}>
      <Icon name="bug_report" size={12} /> {issue.issueKey}
    </a>
  ) : (
    <span className={`jira-badge${closed ? ' jira-badge--closed' : ''}`}><Icon name="bug_report" size={12} /> {issue.issueKey}</span>
  )
}

/** The header button of a failure: the issue when there is one, otherwise Open in Jira. */
export function JiraIssueAction({ failedOccurrenceId, enabled }) {
  const { t } = useTranslation('executions')
  const [issue, setIssue] = useState(undefined)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState(null)

  useEffect(() => {
    let alive = true

    issueTrackerService.getIssues([failedOccurrenceId])
      .then(r => alive && setIssue(r?.data?.[0] ?? null))
      .catch(() => alive && setIssue(null))

    return () => { alive = false }
  }, [failedOccurrenceId])

  if (issue === undefined) return null

  if (issue?.issueKey && issue.state !== ISSUE_STATE.failed) {
    return issue.issueUrl ? (
      <a className="dtl-btn dtl-btn--secondary" href={issue.issueUrl} target="_blank" rel="noreferrer" title={issue.state === ISSUE_STATE.closed ? t('failed.jira.closed') : undefined}>
        <Icon name="bug_report" size={17} /> {issue.issueKey}
      </a>
    ) : (
      <span className="dtl-btn dtl-btn--secondary"><Icon name="bug_report" size={17} /> {issue.issueKey}</span>
    )
  }

  if (!enabled) return null

  const open = async () => {
    setBusy(true)
    setError(null)

    try {
      const response = await issueTrackerService.open(failedOccurrenceId)

      setIssue(response?.data ?? null)
    } catch (e) {
      setError(e.message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <button type="button" className="dtl-btn dtl-btn--secondary" data-tour="failed.open-in-jira" onClick={open} disabled={busy} title={error ?? issue?.lastError ?? undefined}>
      <Icon name={error || issue?.state === ISSUE_STATE.failed ? 'error' : 'bug_report'} size={17} />
      {busy ? t('failed.jira.opening') : (error || issue?.state === ISSUE_STATE.failed) ? t('failed.jira.retry') : t('failed.jira.openInJira')}
    </button>
  )
}
