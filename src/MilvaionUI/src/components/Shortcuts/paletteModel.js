import { fuzzyFilter } from '../../utils/fuzzyMatch'
import { isPanelPath } from '../../utils/recentItems'

/*
 * What the command palette lists, kept apart from the component so it can be tested: the kinds of
 * records the search returns, turning the API's answer into rows, and putting the groups together.
 */

/** The shortest term the search API answers. */
export const MIN_TERM_LENGTH = 2

/** How long typing has to pause before the records are searched, in milliseconds. */
export const SEARCH_DEBOUNCE_MS = 200

/** Each kind of record the search returns, with its icon and the key of its name in the shortcuts namespace. */
export const RECORD_TYPES = {
  job: { icon: 'work', labelKey: 'types.job' },
  workflow: { icon: 'account_tree', labelKey: 'types.workflow' },
  worker: { icon: 'engineering', labelKey: 'types.worker' },
  trigger: { icon: 'bolt', labelKey: 'types.trigger' },
  aiConnection: { icon: 'smart_toy', labelKey: 'types.aiConnection' },
  connector: { icon: 'extension', labelKey: 'types.connector' },
  knowledgeBase: { icon: 'menu_book', labelKey: 'types.knowledgeBase' },
}

/** The order of the groups in the list. */
export const SECTION_ORDER = ['recent', 'records', 'actions', 'pages']

/** Should the records be searched for this text? */
export function isSearchable(query) {
  return String(query ?? '').trim().length >= MIN_TERM_LENGTH
}

/** The hits of a search answer that can be shown and opened; anything malformed is left out. */
export function recordsFromResponse(response) {
  const data = Array.isArray(response) ? response : Array.isArray(response?.data) ? response.data : Array.isArray(response?.data?.data) ? response.data.data : []

  return data
    .filter(hit => hit && RECORD_TYPES[hit.type] && hit.id != null && isPanelPath(hit.url))
    .map(hit => ({
      type: hit.type,
      id: String(hit.id),
      name: typeof hit.name === 'string' && hit.name ? hit.name : String(hit.id),
      subtitle: typeof hit.subtitle === 'string' ? hit.subtitle : '',
      url: hit.url,
    }))
}

/** A record (from the search or the recent list) as a row of the palette. */
export function recordItem(record, section, typeLabel) {
  return {
    key: `${section}:${record.type}:${record.id}`,
    kind: 'record',
    icon: RECORD_TYPES[record.type]?.icon ?? 'description',
    label: record.name,
    subtitle: record.subtitle,
    typeLabel,
    url: record.url,
    record,
  }
}

/**
 * The pages of the menu and the settings sections the user may open, as rows.
 * @param {{ navItems: Array, settingsGroups: Array, showSettings: boolean, translate: (key: string) => string, extraPages?: Array }} options
 *   `settingsGroups` are already filtered by permission (visibleSettingsGroups).
 */
export function pageItems({ navItems = [], settingsGroups = [], showSettings = false, translate, extraPages = [] }) {
  const items = []
  const add = (to, icon, label, subtitle = '') => items.push({ key: `page:${to}`, kind: 'page', icon, label, subtitle, url: to })

  for (const item of navItems) {
    if (item.children) {
      const group = translate(item.labelKey)
      for (const child of item.children) add(child.to, child.icon, translate(child.labelKey), group)
    } else {
      add(item.to, item.icon, translate(item.labelKey), item.titleKey ? translate(item.titleKey) : '')
    }
  }

  for (const page of extraPages) add(page.to, page.icon, translate(page.labelKey), page.subtitleKey ? translate(page.subtitleKey) : '')

  if (showSettings) {
    const settings = translate('layout:nav.settings')
    add('/settings', 'settings', settings)

    for (const group of settingsGroups) {
      for (const section of group.sections) add(`/settings/${section.id}`, section.icon, section.label, `${settings} › ${group.label}`)
    }
  }

  return items
}

/**
 * The groups to show, in order, without the empty ones. While the box is empty: recent records, the
 * actions and every page. While typing: the records found and the pages and actions that match.
 */
export function buildSections({ query = '', recent = [], records = [], pages = [], actions = [] }) {
  const typing = String(query).trim().length > 0
  const textOf = item => [item.label, item.subtitle ? `${item.subtitle} ${item.label}` : null, ...(item.keywords ?? [])]

  const groups = typing
    ? { records, pages: fuzzyFilter(pages, query, textOf), actions: fuzzyFilter(actions, query, textOf) }
    : { recent, actions, pages }

  return SECTION_ORDER
    .filter(id => groups[id]?.length)
    .map(id => ({ id, items: groups[id] }))
}

/** The rows of all groups in one list, as the keyboard moves through them. */
export function flattenSections(sections) {
  return sections.flatMap(section => section.items)
}
