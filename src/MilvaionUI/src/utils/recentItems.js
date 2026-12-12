/*
 * The records a user opened last (jobs, workflows, workers ...), kept in this browser per project.
 * The command palette lists them while its search box is empty.
 */

export const RECENT_LIMIT = 5

const PREFIX = 'milvaion.recent.'

/** The storage key of a project's list; projects off keep one list under "default". */
export function recentStorageKey(projectSlug) {
  return PREFIX + (projectSlug || 'default')
}

const text = (value, max) => (typeof value === 'string' ? value.slice(0, max) : value == null ? '' : String(value).slice(0, max))

/** A path inside the panel: starts with one "/", never another site. */
export function isPanelPath(url) {
  return typeof url === 'string' && url.startsWith('/') && !url.startsWith('//') && !url.includes('\\')
}

/** The item as it is stored, or null when it lacks what is needed to open it again. */
export function cleanRecent(item) {
  if (!item || typeof item !== 'object') return null

  const type = text(item.type, 40)
  const id = text(item.id, 200)
  const url = text(item.url, 500)

  if (!type || !id || !isPanelPath(url)) return null

  return { type, id, name: text(item.name, 200) || id, subtitle: text(item.subtitle, 200), url }
}

const sameRecord = (a, b) => a.type === b.type && a.id === b.id

/** The list with `item` first: an earlier entry of the same record goes, the oldest past the limit too. */
export function addRecent(list, item, limit = RECENT_LIMIT) {
  const entry = cleanRecent(item)
  const current = Array.isArray(list) ? list.map(cleanRecent).filter(Boolean) : []

  if (!entry) return current.slice(0, limit)

  return [entry, ...current.filter(existing => !sameRecord(existing, entry))].slice(0, limit)
}

/** The stored list; anything unreadable counts as an empty list. */
export function parseRecent(raw, limit = RECENT_LIMIT) {
  if (!raw) return []

  try {
    const value = JSON.parse(raw)
    return Array.isArray(value) ? value.map(cleanRecent).filter(Boolean).slice(0, limit) : []
  } catch {
    return []
  }
}

const storageOf = (storage) => {
  if (storage) return storage
  try {
    return globalThis.localStorage ?? null
  } catch {
    return null
  }
}

/** The recent records of a project. */
export function readRecent(projectSlug, storage) {
  const store = storageOf(storage)
  if (!store) return []

  try {
    return parseRecent(store.getItem(recentStorageKey(projectSlug)))
  } catch {
    return []
  }
}

/** Puts a record first in a project's list and returns the new list. Storage turned off is not an error. */
export function recordRecent(projectSlug, item, storage) {
  const store = storageOf(storage)
  const next = addRecent(readRecent(projectSlug, store), item)

  if (store) {
    try {
      store.setItem(recentStorageKey(projectSlug), JSON.stringify(next))
    } catch {
      // Private mode or a full storage: the palette just remembers less.
    }
  }

  return next
}
