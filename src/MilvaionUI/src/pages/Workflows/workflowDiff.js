/** Helpers for showing what differs between two versions of a workflow. */

import { t } from '../../i18n'

const LIMIT = 160

/** The changes the API reports; anything else is shown as it comes. */
const KNOWN_CHANGES = ['added', 'removed', 'changed']

/** A change of a step or a connection in words. */
export const changeText = (change) => KNOWN_CHANGES.includes(change) ? t(`workflows:diff.change.${change}`) : change

/** A value of the diff as short text, and the whole of it for a tooltip. A missing value is shown as such. */
export function diffValueText(value) {
  if (value === undefined || value === null) return { text: t('workflows:diff.none'), full: undefined }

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

    for (const [change, n] of byChange) {
      parts.push(KNOWN_CHANGES.includes(change)
        ? t(`workflows:diff.summary.${noun}.${change}`, { count: n })
        : t(`workflows:diff.summary.${noun}.other`, { count: n, change }))
    }
  }

  if (diff?.settings?.length) parts.push(t('workflows:diff.summary.settingsChanged', { count: diff.settings.length }))
  count(diff?.steps, 'steps')
  count(diff?.edges, 'connections')

  return parts.length > 0 ? parts.join(t('workflows:listSeparator')) : t('workflows:diff.summary.none')
}
