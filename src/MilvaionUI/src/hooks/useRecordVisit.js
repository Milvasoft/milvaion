import { useEffect } from 'react'
import { currentProjectSlug } from '../services/projectState'
import { recordRecent } from '../utils/recentItems'

/**
 * Remembers that the user opened a record, for the "Recent" group of the command palette.
 * Called by the detail pages once the record has loaded; does nothing until `name` is known.
 * @param {{ type: string, id: string, name?: string, subtitle?: string, url: string } | null} record
 */
export default function useRecordVisit(record) {
  const type = record?.type
  const id = record?.id
  const name = record?.name
  const subtitle = record?.subtitle
  const url = record?.url

  useEffect(() => {
    if (!type || !id || !name || !url) return
    recordRecent(currentProjectSlug(), { type, id, name, subtitle, url })
  }, [type, id, name, subtitle, url])
}
