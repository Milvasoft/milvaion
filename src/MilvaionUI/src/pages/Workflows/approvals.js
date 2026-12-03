/**
 * Approval nodes: their settings in the builder, their state in a run and the answer sent for
 * them. No React in here.
 */

import { t } from '../../i18n'

export const APPROVAL = 6
export const WAIT_FOR_EVENT = 5

const RUNNING = 1

/* ── Settings ────────────────────────────────────────────────────────────── */

/** The form schema as the editor shows it; empty when there is none. */
export const formText = (form) => form == null ? '' : JSON.stringify(form, null, 2)

/** The form schema typed in the editor: null when empty, an object, or the reason it is neither. */
export function formFromText(text) {
  if (!text?.trim()) return { value: null }

  try {
    const value = JSON.parse(text)

    return value && typeof value === 'object' && !Array.isArray(value) ? { value } : { error: t('workflows:approvals.formNotObject') }
  } catch (err) {
    return { error: err.message }
  }
}

/** Whether the text holds this form, however it is laid out. */
export function sameForm(text, form) {
  const parsed = formFromText(text)

  return !parsed.error && JSON.stringify(parsed.value ?? null) === JSON.stringify(form ?? null)
}

/** The names with one more, trimmed; the same list when it is empty or there already. */
export function addName(names, name) {
  const trimmed = (name ?? '').trim()

  if (!trimmed || names.some(n => n.toLowerCase() === trimmed.toLowerCase())) return names

  return [...names, trimmed]
}

/* ── In a run ────────────────────────────────────────────────────────────── */

/** Whether a node without a job waits for something outside the run: an event or an answer. */
export const isWaitingNode = (stepRun, nodeType) =>
  !!stepRun && stepRun.status === RUNNING && !stepRun.occurrenceId && (nodeType === APPROVAL || nodeType === WAIT_FOR_EVENT)

/** Who answered through a link: the channel it was sent to and its address, when known. */
function linkText(channel, address) {
  const withAddress = !!address && address !== channel

  if (channel) return withAddress ? t('workflows:approvals.byLinkFromAddress', { channel, address }) : t('workflows:approvals.byLinkFrom', { channel })

  return withAddress ? t('workflows:approvals.byLinkAddress', { address }) : t('workflows:approvals.byLink')
}

/** The answer recorded as the result of an Approval node, or null. */
export function approvalAnswer(stepRun) {
  if (!stepRun || stepRun.status === RUNNING) return null
  if (stepRun.port === 'timeout') return { timedOut: true }

  let result

  try {
    result = typeof stepRun.outputData === 'string' ? JSON.parse(stepRun.outputData) : stepRun.outputData
  } catch {
    result = null
  }

  if (!result || typeof result !== 'object') return stepRun.port ? { approved: stepRun.port === 'approved' } : null

  return {
    approved: result.approved === true,
    comment: result.comment || null,
    form: result.form ?? null,
    by: result.respondedBy === 'link' ? linkText(result.channel, result.address) : result.userName || t('workflows:approvals.byUser'),
    at: result.respondedAt ?? stepRun.endTime ?? null,
  }
}

/** The approvals of a list that belong to the steps of a run, by step key. */
export const approvalsByStepKey = (approvals) => new Map((approvals ?? []).map(a => [a.stepKey, a]))

/* ── Answering ───────────────────────────────────────────────────────────── */

/**
 * The body of `POST /workflows/approvals/respond`, or the reason it cannot be sent. A form is
 * sent only to approve; `formState` is what the form editor reports: `{ value }` or `{ error }`.
 */
export function decisionRequest({ approval, approved, comment, formState }) {
  const text = (comment ?? '').trim()

  if (text.length > 2000) return { error: t('workflows:approvals.commentTooLong') }

  if (approved && approval.form) {
    if (!formState || formState.error) return { error: formState?.error ?? t('workflows:approvals.fillForm') }

    return { body: { approvalId: approval.approvalId, approved: true, comment: text || null, form: formState.value } }
  }

  return { body: { approvalId: approval.approvalId, approved, comment: text || null, form: null } }
}
