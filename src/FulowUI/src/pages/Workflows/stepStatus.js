import { t as translate } from '../../i18n'
import { APPROVAL, isWaitingNode } from './approvals'

/** The colour key of each step run status. */
const stepStatusColors = { 0: 'pending', 1: 'running', 2: 'completed', 3: 'failed', 4: 'skipped', 5: 'cancelled', 6: 'delayed' }

/** The statuses of step runs in words, by status. */
const stepStatusLabels = () => Object.fromEntries(Object.entries(stepStatusColors).map(([status, key]) => [status, translate(`workflows:stepStatus.${key}`)]))

/** True while an agent step waits for someone to decide on a tool call. */
export const agentWaits = (stepRun) => stepRun?.agent?.awaitingApproval?.length > 0

/** The status of a step run in words: a node that waits for an event or an answer is not "running". */
export const stepStatusLabel = (stepRun, nodeType) => isWaitingNode(stepRun, nodeType)
  ? translate(nodeType === APPROVAL ? 'workflows:stepStatus.awaitingApproval' : 'workflows:stepStatus.waiting')
  : agentWaits(stepRun) ? translate('workflows:stepStatus.awaitingDecision') : stepStatusLabels()[stepRun.status]

/** The colour key of a step run, as the run page and the workspace's last run draw it. */
export const stepStatusColor = (stepRun, nodeType) => isWaitingNode(stepRun, nodeType) || agentWaits(stepRun) ? 'waiting' : stepStatusColors[stepRun.status]
