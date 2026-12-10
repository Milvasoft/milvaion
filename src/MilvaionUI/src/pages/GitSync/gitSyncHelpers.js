/**
 * Pure helpers of the Git sync page, kept apart from React so they can be tested.
 */

export const AUTH_KINDS = ['None', 'Token', 'SshKey']
export const CONFLICT_POLICIES = ['Manual', 'RepositoryWins', 'MilvaionWins']

export const emptyConnection = () => ({
  repositoryUrl: '',
  branch: 'main',
  path: '',
  authKind: 'Token',
  secretName: '',
  tokenUserName: '',
  conflictPolicy: 'Manual',
  allowDeletes: false,
  scheduledSyncEnabled: false,
  scheduledSyncIntervalMinutes: 60,
  scheduledSyncDryRun: true,
})

const HTTPS = /^https:\/\/[^\s/@]+\/\S+$/i
const SSH = /^ssh:\/\/\S+$/i
const SCP = /^[A-Za-z0-9._-]+@[A-Za-z0-9.-]+:[A-Za-z0-9._~/-]+$/

/** What kind of URL it is: 'https', 'ssh' or null when it is neither. */
export function urlKind(url) {
  const text = String(url ?? '').trim()

  if (HTTPS.test(text)) return 'https'
  if (SSH.test(text) || SCP.test(text)) return 'ssh'

  return null
}

/**
 * The first problem of the connection form, as a key of the gitSync namespace; null when it can be saved.
 * The API checks the same and more (the secret must exist).
 */
export function validateConnection(form) {
  const kind = urlKind(form.repositoryUrl)

  if (!kind) return 'validation.url'
  if (/^https:\/\/[^/]*@/i.test(form.repositoryUrl.trim())) return 'validation.urlCredentials'
  if (form.authKind === 'Token' && kind !== 'https') return 'validation.tokenNeedsHttps'
  if (form.authKind === 'SshKey' && kind !== 'ssh') return 'validation.sshNeedsSsh'
  if (form.authKind !== 'None' && !String(form.secretName ?? '').trim()) return 'validation.secret'
  if (!/^[A-Za-z0-9._/-]{1,200}$/.test(String(form.branch ?? '').trim()) || form.branch.includes('..')) return 'validation.branch'
  if (String(form.path ?? '').split(/[\\/]/).some(s => s === '..' || s.toLowerCase() === '.git')) return 'validation.path'

  const interval = Number(form.scheduledSyncIntervalMinutes)

  if (form.scheduledSyncEnabled && (!Number.isInteger(interval) || interval < 5 || interval > 10080)) return 'validation.interval'

  return null
}

/** The request body of a save. */
export function toConnectionPayload(form) {
  return {
    repositoryUrl: form.repositoryUrl.trim(),
    branch: String(form.branch ?? '').trim() || 'main',
    path: String(form.path ?? '').trim(),
    authKind: form.authKind,
    secretName: form.authKind === 'None' ? null : form.secretName.trim(),
    tokenUserName: form.authKind === 'Token' ? (String(form.tokenUserName ?? '').trim() || null) : null,
    conflictPolicy: form.conflictPolicy,
    allowDeletes: !!form.allowDeletes,
    scheduledSyncEnabled: !!form.scheduledSyncEnabled,
    scheduledSyncIntervalMinutes: Number(form.scheduledSyncIntervalMinutes) || 60,
    scheduledSyncDryRun: !!form.scheduledSyncDryRun,
  }
}

/** The form from a saved connection. */
export const fromConnection = (connection) => ({ ...emptyConnection(), ...connection, secretName: connection?.secretName ?? '', tokenUserName: connection?.tokenUserName ?? '', path: connection?.path ?? '' })

/** The first characters of a commit. */
export const shortCommit = (commit) => (commit ? String(commit).slice(0, 10) : '')

/** The plan's items split into those that differ and those that do not. */
export function splitPlan(plan) {
  const items = plan?.items ?? []

  return {
    changes: items.filter(item => item.change !== 'Unchanged'),
    unchanged: items.filter(item => item.change === 'Unchanged'),
  }
}

/** The keys the plan selects on its own. */
export const initialSelection = (plan) => new Set((plan?.items ?? []).filter(item => item.selected && item.action !== 'None').map(item => item.key))

/** Whether an item can be chosen for the pull. */
export const isApplicable = (item) => item.action !== 'None'

/** The tone of a change for its badge. */
export function changeTone(item) {
  if (item.conflict) return 'danger'

  switch (item.change) {
    case 'AddedInRepository':
    case 'ChangedInRepository':
      return 'info'
    case 'DeletedInRepository':
      return 'warning'
    case 'ChangedInMilvaion':
    case 'AddedInMilvaion':
    case 'DeletedInMilvaion':
      return 'muted'
    default:
      return 'success'
  }
}

/** Status of the last operation for its badge. */
export function statusTone(status) {
  switch (status) {
    case 'Succeeded': return 'success'
    case 'Failed': return 'danger'
    case 'NothingToDo': return 'muted'
    default: return 'muted'
  }
}
