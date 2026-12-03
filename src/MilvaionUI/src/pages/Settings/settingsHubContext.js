import { createContext, useContext } from 'react'

/**
 * Set by the settings hub around the section it shows. A page that finds it leaves its title
 * to the hub, which already shows the section name, and puts its buttons in the hub's header.
 *
 * `actionsEl` is the hub header's slot for buttons (null until it is mounted), `setCount`
 * shows a number beside the section title.
 */
export const SettingsHubContext = createContext(null)

export function useSettingsHub() {
  return useContext(SettingsHubContext)
}
