/**
 * The import wizard without React: the sources, the steps, which items are selected, and how a
 * plan and a report are summed up. Kept free of components so it can be tested on its own.
 */

/** The tools Milvaion imports from, in the order the wizard offers them. */
export const IMPORT_SOURCES = [
  {
    id: 'N8n',
    label: 'n8n',
    icon: 'account_tree',
    accept: '.json',
    what: 'Workflows',
    hint: 'Workflow JSON: Download in the editor, or n8n export:workflow --all. One or many files.',
  },
  {
    id: 'Kestra',
    label: 'Kestra',
    icon: 'schema',
    accept: '.yml,.yaml,.json',
    what: 'Workflows',
    hint: 'Flow YAML, one flow per document. Several flows may share one file, separated by ---.',
  },
  {
    id: 'Crontab',
    label: 'crontab',
    icon: 'schedule',
    accept: '.txt,.cron,*',
    what: 'Jobs',
    hint: 'The output of crontab -l, or /etc/crontab and the files of /etc/cron.d.',
  },
  {
    id: 'Kubernetes',
    label: 'Kubernetes CronJob',
    icon: 'deployed_code',
    accept: '.yml,.yaml,.json',
    what: 'Jobs',
    hint: 'CronJob manifests, one or many documents, or kubectl get cronjobs -A -o json.',
  },
  {
    id: 'Hangfire',
    label: 'Hangfire',
    icon: 'bolt',
    accept: '.csv,.json',
    what: 'Jobs',
    hint: 'The rows of the Hash table whose key starts with recurring-job: (CSV or JSON), Redis hashes as JSON, or a JSON list of recurring jobs.',
  },
  {
    id: 'Quartz',
    label: 'Quartz.NET',
    icon: 'timer',
    accept: '.xml,.csv,.json',
    what: 'Jobs',
    hint: 'quartz_jobs.xml, or exports of the QRTZ_* tables named after the table (QRTZ_TRIGGERS.csv, …).',
  },
  {
    id: 'Temporal',
    label: 'Temporal',
    icon: 'event_repeat',
    accept: '.json,.jsonl',
    what: 'Schedules only',
    hint: 'temporal schedule list --output json, or temporal schedule describe --schedule-id … --output json. Workflow code is not imported.',
  },
]

export const WIZARD_STEPS = [
  { id: 'source', label: 'Source' },
  { id: 'files', label: 'Files' },
  { id: 'plan', label: 'Plan' },
  { id: 'select', label: 'Choose' },
  { id: 'report', label: 'Report' },
]

/** The same limits the API has. */
export const MAX_FILES = 200
export const MAX_TOTAL_BYTES = 5 * 1024 * 1024

export const findSource = (id) => IMPORT_SOURCES.find(source => source.id === id) ?? null

/** The index of a step. */
export const stepIndex = (id) => WIZARD_STEPS.findIndex(step => step.id === id)

/** Whether the wizard may go on from its current step. */
export function canContinue(state) {
  switch (state.step) {
    case 'source':
      return findSource(state.source) !== null
    case 'files':
      return state.files.some(file => file.content.trim().length > 0) && filesProblem(state.files) === null
    case 'plan':
      return Boolean(state.plan) && state.plan.items.some(item => item.status !== 'Unsupported')
    case 'select':
      return selectedKeys(state.plan, state.selection).length > 0
    default:
      return false
  }
}

/** Why the files cannot be sent, or null. */
export function filesProblem(files) {
  if (files.length > MAX_FILES) return `An import takes at most ${MAX_FILES} files.`

  const bytes = files.reduce((sum, file) => sum + new TextEncoder().encode(file.content).length, 0)

  if (bytes > MAX_TOTAL_BYTES) return `The files are larger than ${MAX_TOTAL_BYTES / 1024 / 1024} MB together.`

  return null
}

/** Pasted text as a file. */
export const pastedFile = (text, source) => ({ name: `pasted${findSource(source)?.accept.split(',')[0].replace('*', '') ?? ''}`, content: text })

/** The files with one added, or replaced when a file of that name is there. */
export function withFile(files, file) {
  return [...files.filter(f => f.name !== file.name), file]
}

/** The items apply would change, selected at the start: everything that can be imported and is not unchanged. */
export function defaultSelection(plan) {
  return new Set((plan?.items ?? []).filter(item => item.status !== 'Unsupported' && item.action !== 'Skip').map(item => item.key))
}

/**
 * The selection with an item switched. Selecting an item selects what it depends on, since apply
 * creates those too; deselecting one deselects the items that depend on it.
 */
export function toggleItem(plan, selection, key) {
  const items = plan?.items ?? []
  const item = items.find(i => i.key === key)
  const next = new Set(selection)

  if (!item || item.status === 'Unsupported') return next

  if (next.has(key)) {
    const remove = (k) => {
      next.delete(k)
      items.filter(i => (i.dependsOn ?? []).includes(k) && next.has(i.key)).forEach(i => remove(i.key))
    }

    remove(key)
  } else {
    const add = (k) => {
      const found = items.find(i => i.key === k)

      if (!found || found.status === 'Unsupported' || next.has(k)) return

      next.add(k)
      for (const dependency of found.dependsOn ?? []) add(dependency)
    }

    add(key)
  }

  return next
}

/** Selects or clears every item that can be imported. */
export function selectAll(plan, on) {
  return on ? new Set((plan?.items ?? []).filter(item => item.status !== 'Unsupported').map(item => item.key)) : new Set()
}

/** The keys apply gets, in the order of the plan. */
export function selectedKeys(plan, selection) {
  return (plan?.items ?? []).filter(item => selection?.has(item.key) && item.status !== 'Unsupported').map(item => item.key)
}

/** What apply would do with the selection: created, updated, unchanged, disabled. */
export function selectionSummary(plan, selection) {
  const chosen = (plan?.items ?? []).filter(item => selection?.has(item.key))

  return {
    total: chosen.length,
    create: chosen.filter(item => item.action === 'Create').length,
    update: chosen.filter(item => item.action === 'Update').length,
    unchanged: chosen.filter(item => item.action === 'Skip').length,
    disabled: chosen.filter(item => item.status === 'NeedsAttention' && item.action !== 'Skip').length,
    missingSecrets: (plan?.secrets ?? []).filter(secret => !secret.exists && secret.items.some(key => selection?.has(key))).map(secret => secret.name),
  }
}

export const STATUS_LABELS = {
  Converted: 'Converted',
  NeedsAttention: 'Needs attention',
  Unsupported: 'Unsupported',
}

export const ACTION_LABELS = {
  Create: 'Create',
  Update: 'Update',
  Skip: 'Unchanged',
  None: 'Not created',
}

/** A CSS modifier for a status. */
export const statusTone = (status) => ({ Converted: 'ok', NeedsAttention: 'warn', Unsupported: 'bad' })[status] ?? 'muted'

/** Items grouped by status, in the order the plan shows them. */
export function groupByStatus(items) {
  const groups = { NeedsAttention: [], Converted: [], Unsupported: [] }

  for (const item of items ?? []) (groups[item.status] ?? groups.Unsupported).push(item)

  return groups
}

/** The steps of a workflow item that need attention, with their notes. */
export function stepsToFinish(item) {
  const steps = []
  const walk = (workflow) => {
    if (!workflow) return

    for (const step of workflow.steps ?? []) {
      if (step.status !== 'Converted') steps.push({ workflow: workflow.name, step })
    }

    for (const child of workflow.children ?? []) walk(child)
  }

  walk(item?.workflow)

  return steps
}

/** Where the dashboard shows an applied item. */
export function entityPath(row) {
  if (!row?.entityId) return null

  return row.kind === 'Workflow' ? `/workflows/${row.entityId}/builder` : `/jobs/${row.entityId}`
}

/** Counts of a report, for its heading. */
export function reportSummary(report) {
  const items = report?.items ?? []

  return {
    created: items.filter(item => item.result === 'Created').length,
    updated: items.filter(item => item.result === 'Updated').length,
    unchanged: items.filter(item => item.result === 'Unchanged').length,
    leftAlone: items.filter(item => item.result === 'Changed in Milvaion, left as it is').length,
    notCreated: items.filter(item => !item.entityId).length,
    disabled: items.filter(item => item.entityId && !item.isActive).length,
  }
}

/** A base64 zip as a Blob for download. */
export function zipBlob(base64) {
  const binary = atob(base64)
  const bytes = new Uint8Array(binary.length)

  for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i)

  return new Blob([bytes], { type: 'application/zip' })
}

/** The request body of plan, apply and files. */
export function importRequest(state, keys) {
  const options = Object.fromEntries(Object.entries(state.options ?? {}).filter(([, value]) => typeof value === 'string' && value.trim() !== '').map(([key, value]) => [key, value.trim()]))

  return {
    source: state.source,
    files: state.files.filter(file => file.content.trim().length > 0),
    options,
    ...(keys ? { keys } : {}),
  }
}

export const initialWizardState = (source = null) => ({
  step: source && findSource(source) ? 'files' : 'source',
  source: findSource(source) ? source : null,
  files: [],
  options: {},
  plan: null,
  selection: new Set(),
  report: null,
})
