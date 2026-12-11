import { useEffect, useState } from 'react'
import connectorService from '../../../services/connectorService'
import { appTypes } from './connectorSteps'

// One request per page: both palettes and the builder read the same list.
let loading = null
let loaded = []

const dataOf = (response) => response?.data?.data ?? response?.data ?? []

/** Loads the apps (connectors of the catalog) once. Without the permission to list connectors there are none. */
export function loadAppTypes() {
  loading ??= connectorService.getCatalog()
    .then(response => {
      loaded = appTypes(dataOf(response))
      return loaded
    })
    .catch(() => {
      loading = null
      return []
    })

  return loading
}

/** The apps loaded so far, for code that is not a component. */
export const knownAppTypes = () => loaded

/** The apps of the palette, empty until they are loaded. */
export function useAppTypes() {
  const [types, setTypes] = useState(loaded)

  useEffect(() => {
    let alive = true

    loadAppTypes().then(list => { if (alive) setTypes(list) })

    return () => { alive = false }
  }, [])

  return types
}
