import PropTypes from 'prop-types'
import { Trans, useTranslation } from 'react-i18next'
import JsonView from '../../components/JsonView'
import { formatDate } from '../../utils/dateUtils'
import ApprovalDecision from '../Approvals/ApprovalDecision'
import { approvalAnswer, isWaitingNode, APPROVAL } from './approvals'
import { wakeDescription } from './workflowEvents'
import '../Approvals/Approvals.css'

/** A setting as written, when it holds expressions: only approvers get it filled in. */
function Written({ text }) {
  const { t } = useTranslation('workflows')

  return typeof text === 'string' && text.includes('{{')
    ? <><code>{text}</code> <span className="wfr-approval-written">{t('approvals.panel.asWritten')}</span></>
    : text
}

const namesOf = (list) => Array.isArray(list) && list.length > 0 ? list.join(', ') : null

/**
 * An Approval node in a run. While it waits, an approver answers it here; anyone else sees what
 * it asks and who may answer. Once answered, it shows the answer.
 *
 * @param approval The approval as the approvals list gives it to an approver of it; null for
 * anyone else, who sees the settings of the step instead.
 */
function RunApprovalPanel({ step, stepRun, approval, onAnswered }) {
  const { t } = useTranslation('workflows')
  const config = step.config ?? {}
  const waiting = isWaitingNode(stepRun, APPROVAL)
  const answer = approvalAnswer(stepRun)
  // What the approvers were asked, filled in: from the approvals list for an approver, and from
  // the run for anyone who can read it.
  const asked = approval ?? stepRun.approval ?? null
  const roles = namesOf(approval?.approverRoles ?? config.approverRoles)
  const channels = namesOf(stepRun.approval?.channels ?? config.channels)
  const sentTo = stepRun.approval?.sentTo ?? []

  return (
    <div className="wfr-approval">
      <dl className="wfr-wait">
        <dt>{t('approvals.panel.asks')}</dt>
        <dd>{asked ? asked.title : <Written text={config.title} />}</dd>
        {(asked ? asked.message : config.message) && (
          <>
            <dt>{t('common:fields.message')}</dt>
            <dd>{asked ? asked.message : <Written text={config.message} />}</dd>
          </>
        )}
        <dt>{t('approvals.panel.approvers')}</dt>
        <dd>
          {config.allowLinkDecision === true
            ? (roles ? t('approvals.panel.rolesAndLink', { roles }) : t('approvals.panel.noRoleAndLink'))
            : roles ?? t('approvals.panel.noRole')}
        </dd>
        {channels && (
          <>
            <dt>{t('approvals.panel.channels')}</dt>
            <dd>{channels}</dd>
          </>
        )}
        {sentTo.length > 0 && (
          <>
            <dt>{t('approvals.panel.sentTo')}</dt>
            <dd>
              <ul className="wfr-approval-sent">
                {sentTo.map((d, i) => (
                  <li key={`${d.channel}-${i}`}>
                    {d.channel}{d.address && d.address !== d.channel ? ` (${d.address})` : ''}, {formatDate(d.sentAt)}
                  </li>
                ))}
              </ul>
            </dd>
          </>
        )}
        {channels && sentTo.length === 0 && stepRun.approval && (
          <>
            <dt>{t('approvals.panel.sentTo')}</dt>
            <dd>{t('approvals.panel.notSent')}</dd>
          </>
        )}
        {stepRun.startTime && (
          <>
            <dt>{waiting ? t('run.wait.waitingSince') : t('approvals.panel.askedAt')}</dt>
            <dd>{formatDate(stepRun.startTime)}</dd>
          </>
        )}
        {waiting && stepRun.wakeAt && (
          <>
            <dt>{t('run.wait.timesOut')}</dt>
            <dd>{formatDate(stepRun.wakeAt)}</dd>
          </>
        )}
        {answer && !answer.timedOut && (
          <>
            <dt>{t('approvals.panel.answer')}</dt>
            <dd>
              <Trans
                t={t}
                i18nKey={`approvals.panel.${answer.approved ? 'approved' : 'rejected'}${answer.by ? 'By' : ''}${answer.at ? 'At' : ''}`}
                values={{ by: answer.by, date: answer.at ? formatDate(answer.at) : undefined }}
                components={{ b: <strong /> }}
              />
            </dd>
            {answer.comment && (
              <>
                <dt>{t('approvals.panel.comment')}</dt>
                <dd>{answer.comment}</dd>
              </>
            )}
          </>
        )}
        {answer?.timedOut && (
          <>
            <dt>{t('approvals.panel.answer')}</dt>
            <dd>{stepRun.endTime ? t('approvals.panel.timedOutAt', { date: formatDate(stepRun.endTime) }) : t('approvals.panel.timedOut')}</dd>
          </>
        )}
        {waiting && stepRun.wakeAt && <span className="wfr-wait-note">{wakeDescription(stepRun, Date.now(), 'answer')}</span>}
      </dl>

      {answer?.form && <JsonView data={answer.form} name="form" maxHeight={240} collapsible />}

      {waiting && approval && <ApprovalDecision key={approval.approvalId} approval={approval} onAnswered={onAnswered} />}

      {waiting && !approval && (
        <p className="wfr-approval-note">
          {roles
            ? t('approvals.panel.onlyRoles', { roles })
            : t('approvals.panel.throughLinks')}
        </p>
      )}
    </div>
  )
}

RunApprovalPanel.propTypes = {
  step: PropTypes.object.isRequired,
  stepRun: PropTypes.object.isRequired,
  approval: PropTypes.object,
  onAnswered: PropTypes.func.isRequired,
}

export default RunApprovalPanel
