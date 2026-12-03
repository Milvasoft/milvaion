/** Helpers for showing what differs between two versions of a workflow. */

const LIMIT = 160

/** A value of the diff as short text, and the whole of it for a tooltip. A missing value is shown as such. */
export function diffValueText(value) {
  if (value === undefined || value === null) return { text: 'none', full: undefined }

  const full = typeof value === 'string' ? value : JSON.stringify(value)

  return { text: full.length > LIMIT ? `${full.slice(0, LIMIT - 1)}…` : full, full: full.length > LIMIT ? full : undefined }
}

export const isEmptyDiff = (diff) => !diff?.settings?.length && !diff?.steps?.length && !diff?.edges?.length

/** "2 steps changed, 1 connection added", for a line above the details. */
export function summarizeDiff(diff) {
  const parts = []
  const count = (items, noun) => {
    const byChange = new Map()

    for (const item of items ?? []) byChange.set(item.change, (byChange.get(item.change) ?? 0) + 1)

    for (const [change, n] of byChange) parts.push(`${n} ${noun}${n === 1 ? '' : 's'} ${change}`)
  }

  if (diff?.settings?.length) parts.push(`${diff.settings.length} setting${diff.settings.length === 1 ? '' : 's'} changed`)
  count(diff?.steps, 'step')
  count(diff?.edges, 'connection')

  return parts.length > 0 ? parts.join(', ') : 'No differences'
}
