import { useEffect } from 'react'
import { createPortal } from 'react-dom'
import Icon from '../../components/Icon'
import { useSettingsHub } from './settingsHubContext'

/** Buttons for the hub's header, top right. Outside the hub they render where they are. */
export function SettingsActions({ children }) {
  const hub = useSettingsHub()

  if (!hub) return <div className="page-header-actions">{children}</div>
  if (!hub.actionsEl) return null

  return createPortal(children, hub.actionsEl)
}

/**
 * The header of a list page: icon, title and count, with its buttons on the right. Inside the
 * settings hub the title is the hub's, so only the count and the buttons are passed up.
 */
export function PageHeader({ icon, title, count, children }) {
  const hub = useSettingsHub()
  const setCount = hub?.setCount

  useEffect(() => {
    if (!setCount) return undefined

    setCount(count ?? null)

    return () => setCount(null)
  }, [setCount, count])

  if (hub) return children ? <SettingsActions>{children}</SettingsActions> : null

  return (
    <div className="page-header">
      <h1>
        <Icon name={icon} size={28} />
        <span>{title}</span>
        {count != null && <span>({count})</span>}
      </h1>
      {children}
    </div>
  )
}

