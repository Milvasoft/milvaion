import PropTypes from 'prop-types'
import JsonView from '../../components/JsonView'
import { formatDate } from '../../utils/dateUtils'
import ApprovalDecision from '../Approvals/ApprovalDecision'
import { approvalAnswer, isWaitingNode, APPROVAL } from './approvals'
import { wakeDescription } from './workflowEvents'
import '../Approvals/Approvals.css'

/** A setting as written, when it holds expressions: only approvers get it filled in. */
const Written = ({ text }) => typeof text === 'string' && text.includes('{{')
  ? <><code>{text}</code> <span className="wfr-approval-written">(as written in the workflow)</span></>
  : text

const namesOf = (list) => Array.isArray(list) && list.length > 0 ? list.join(', ') : null

/**
 * An Approval node in a run. While it waits, an approver answers it here; anyone else sees what
 * it asks and who may answer. Once answered, it shows the answer.
 *
 * @param approval The approval as the approvals list gives it to an approver of it; null for
 * anyone else, who sees the settings of the step instead.
 */
function RunApprovalPanel({ step, stepRun, approval, onAnswered }) {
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
        <dt>Asks</dt>
        <dd>{asked ? asked.title : <Written text={config.title} />}</dd>
        {(asked ? asked.message : config.message) && (
          <>
            <dt>Message</dt>
            <dd>{asked ? asked.message : <Written text={config.message} />}</dd>
          </>
        )}
        <dt>Approvers</dt>
        <dd>
          {roles ?? 'No role'}
          {config.allowLinkDecision === true && ', and anyone with a link (no sign-in)'}
        </dd>
        {channels && (
          <>
            <dt>Channels</dt>
            <dd>{channels}</dd>
          </>
        )}
        {sentTo.length > 0 && (
          <>
            <dt>Sent to</dt>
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
            <dt>Sent to</dt>
            <dd>No channel has it (yet); it can be answered in Milvaion.</dd>
          </>
        )}
        {stepRun.startTime && (
          <>
            <dt>{waiting ? 'Waiting since' : 'Asked at'}</dt>
            <dd>{formatDate(stepRun.startTime)}</dd>
          </>
        )}
        {waiting && stepRun.wakeAt && (
          <>
            <dt>Times out</dt>
            <dd>{formatDate(stepRun.wakeAt)}</dd>
          </>
        )}
        {answer && !answer.timedOut && (
          <>
            <dt>Answer</dt>
            <dd>
              <strong>{answer.approved ? 'Approved' : 'Rejected'}</strong>
              {answer.by && ` by ${answer.by}`}
              {answer.at && `, ${formatDate(answer.at)}`}
            </dd>
            {answer.comment && (
              <>
                <dt>Comment</dt>
                <dd>{answer.comment}</dd>
              </>
            )}
          </>
        )}
        {answer?.timedOut && (
          <>
            <dt>Answer</dt>
            <dd>None: it timed out{stepRun.endTime ? `, ${formatDate(stepRun.endTime)}` : ''}</dd>
          </>
        )}
        {waiting && stepRun.wakeAt && <span className="wfr-wait-note">{wakeDescription(stepRun, Date.now(), 'an answer')}</span>}
      </dl>

      {answer?.form && <JsonView data={answer.form} name="form" maxHeight={240} collapsible />}

      {waiting && approval && <ApprovalDecision key={approval.approvalId} approval={approval} onAnswered={onAnswered} />}

      {waiting && !approval && (
        <p className="wfr-approval-note">
          {roles
            ? `Only users with an approver role (${roles}) answer it. You do not hold one in this project.`
            : 'It is answered through the links sent to its channels.'}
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
