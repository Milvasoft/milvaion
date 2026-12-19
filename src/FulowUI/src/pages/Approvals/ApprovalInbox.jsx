import { useCallback, useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { Trans, useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'
import workflowService from '../../services/workflowService'
import { formatDate } from '../../utils/dateUtils'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { formatSpan } from '../Workflows/workflowEvents'
import ApprovalDecision from './ApprovalDecision'
import { notifyApprovalsChanged } from './approvalCount'
import { t as translate } from '../../i18n'
import { ListHeader } from '../../components/ListPage'
import useDataChanged from '../../hooks/useDataChanged'
import './Approvals.css'

const REFRESH_MS = 30000

/** Time left before an approval times out, in words. */
const timeLeft = (expiresAt) => {
  const ms = new Date(expiresAt).getTime() - Date.now()

  return ms > 0 ? translate('approvals:inbox.timeLeft', { span: formatSpan(ms) }) : translate('approvals:inbox.timesOutNow')
}

/**
 * The approvals of the project that wait for the signed-in user: those it holds an approver role
 * of. Each is answered here, or on the page of its run.
 */
export default function ApprovalInbox() {
  const { t } = useTranslation('approvals')
  const [approvals, setApprovals] = useState(null)
  const [error, setError] = useState('')
  const [answered, setAnswered] = useState([])

  const load = useCallback(async () => {
    try {
      const response = await workflowService.getApprovals()

      setApprovals(response?.data ?? [])
      setError('')
    } catch (err) {
      setError(getApiErrorMessage(err, translate('approvals:inbox.loadFailed')))
    }
  }, [])

  useDataChanged(() => load())

  useEffect(() => {
    load()

    const timer = setInterval(load, REFRESH_MS)

    return () => clearInterval(timer)
  }, [load])

  const onAnswered = (approval, approved) => {
    setApprovals(list => list.filter(a => a.approvalId !== approval.approvalId))
    setAnswered(list => [{ ...approval, approved }, ...list].slice(0, 5))
    notifyApprovalsChanged()
  }

  return (
    <div className="page apv-page">
      <ListHeader
        icon="how_to_reg"
        title={t('inbox.title')}
        meta={approvals && <span>{t('inbox.total', { count: approvals.length })}</span>}
        actions={
          <button type="button" className="dtl-btn dtl-btn--secondary" onClick={load}>
            <Icon name="refresh" size={18} />
            {t('common:actions.refresh')}
          </button>
        }
      />

      {/* How the inbox works, as two short facts rather than one paragraph. */}
      <ul className="apv-intro" aria-label={t('inbox.title')}>
        <li>
          <span className="apv-intro-icon"><Icon name="badge" size={18} /></span>
          <span>{t('inbox.introWho')}</span>
        </li>
        <li>
          <span className="apv-intro-icon"><Icon name="bolt" size={18} /></span>
          <span>{t('inbox.introFirst')}</span>
        </li>
      </ul>

      {error && <div className="secret-banner is-warning"><Icon name="warning" size={20} /><span>{error}</span></div>}

      {answered.map(a => (
        <div key={a.approvalId} className="apv-answered" role="status">
          <Icon name={a.approved ? 'check_circle' : 'cancel'} size={18} />
          <span>
            <Trans
              t={t}
              i18nKey={a.approved ? 'inbox.answeredApproved' : 'inbox.answeredRejected'}
              values={{ title: a.title }}
              components={{ navlink: <Link to={`/workflows/${a.workflowId}/runs/${a.runId}`} /> }}
            />
          </span>
        </div>
      ))}

      {approvals === null && !error && <p className="apv-empty">{t('common:state.loading')}</p>}

      {approvals?.length === 0 && (
        <div className="apv-empty">
          <Icon name="task_alt" size={32} />
          <p>{t('inbox.empty')}</p>
        </div>
      )}

      <div className="apv-list">
        {approvals?.map(approval => (
          <article key={approval.approvalId} className="apv-card">
            <header className="apv-card-head">
              <div className="apv-card-title">
                <h2>{approval.title}</h2>
                <Link to={`/workflows/${approval.workflowId}/runs/${approval.runId}`} className="apv-card-run">
                  <Icon name="account_tree" size={14} /> {approval.workflowName || t('inbox.workflow')} · {approval.stepKey}
                </Link>
              </div>
              {approval.expiresAt && (
                <span className="apv-expires" title={t('inbox.timesOutAt', { date: formatDate(approval.expiresAt) })}>
                  <Icon name="alarm" size={14} /> {timeLeft(approval.expiresAt)}
                </span>
              )}
            </header>

            {approval.message && <p className="apv-message">{approval.message}</p>}

            <dl className="apv-meta">
              <dt>{t('inbox.waitingSince')}</dt>
              <dd>{approval.startedAt ? formatDate(approval.startedAt) : '—'}</dd>
              <dt>{t('inbox.approverRoles')}</dt>
              <dd>{approval.approverRoles?.length ? approval.approverRoles.join(', ') : '—'}</dd>
            </dl>

            <ApprovalDecision approval={approval} onAnswered={approved => onAnswered(approval, approved)} />
          </article>
        ))}
      </div>
    </div>
  )
}
