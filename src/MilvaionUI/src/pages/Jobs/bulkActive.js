/*
 * Bulk enable / disable on the Jobs list.
 *
 * The API (PUT /jobs/active) switches the selected jobs, the jobs of a tag or a worker, or every job of the current
 * project. External jobs are never switched: their own scheduler owns them, so they cannot be selected either.
 * Kept free of React so the rules are unit tested.
 */

/** Jobs that can be selected for a bulk switch. */
export const isSelectable = (job) => Boolean(job) && !job.isExternal

/** Adds or removes one id. Returns a new Set. */
export function toggleSelected(selected, id) {
  const next = new Set(selected)
  if (next.has(id)) next.delete(id)
  else next.add(id)
  return next
}

/** True when every selectable job on the page is selected (and there is at least one). */
export function allOnPageSelected(selected, jobs) {
  const ids = (jobs || []).filter(isSelectable).map(j => j.id)
  return ids.length > 0 && ids.every(id => selected.has(id))
}

/** Selects every selectable job on the page, or clears them when they all are selected already. */
export function toggleAllOnPage(selected, jobs) {
  const ids = (jobs || []).filter(isSelectable).map(j => j.id)
  const next = new Set(selected)
  if (allOnPageSelected(selected, jobs)) ids.forEach(id => next.delete(id))
  else ids.forEach(id => next.add(id))
  return next
}

/** Drops selected ids that are no longer listed (after a reload, a filter change or a page change). */
export function pruneSelection(selected, jobs) {
  const listed = new Set((jobs || []).filter(isSelectable).map(j => j.id))
  const next = new Set([...selected].filter(id => listed.has(id)))
  return next.size === selected.size ? selected : next
}

/**
 * Builds the request body.
 * scope: 'selected' (needs ids), 'all', 'tag' (needs tag) or 'worker' (needs workerId).
 * Returns null when the scope has nothing to act on.
 */
export function buildBulkRequest({ isActive, scope, ids = [], tag, workerId }) {
  const body = { isActive: Boolean(isActive) }

  switch (scope) {
    case 'selected':
      if (!ids || ids.length === 0) return null
      return { ...body, jobIds: [...ids] }
    case 'all':
      return { ...body, all: true }
    case 'tag':
      if (!tag || !String(tag).trim()) return null
      return { ...body, tag: String(tag).trim() }
    case 'worker':
      if (!workerId || !String(workerId).trim()) return null
      return { ...body, workerId: String(workerId).trim() }
    default:
      return null
  }
}

/** Translation key and values for the confirmation question. */
export function confirmText({ isActive, scope, count, tag, workerId }) {
  const verb = isActive ? 'enable' : 'disable'
  switch (scope) {
    case 'selected': return { key: `bulk.confirm.${verb}Selected`, values: { count } }
    case 'tag': return { key: `bulk.confirm.${verb}Tag`, values: { tag } }
    case 'worker': return { key: `bulk.confirm.${verb}Worker`, values: { worker: workerId } }
    default: return { key: `bulk.confirm.${verb}All`, values: {} }
  }
}

/** Translation key and values for the result of a bulk switch, from the API's answer. */
export function resultText(result, isActive) {
  const changed = result?.changed ?? 0
  const skipped = result?.skippedExternal ?? 0
  const unchanged = Math.max(0, (result?.matched ?? 0) - changed - skipped)
  return {
    key: isActive ? 'bulk.result.enabled' : 'bulk.result.disabled',
    values: { count: changed, unchanged, external: skipped },
  }
}
