import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router-dom'
import Select from '../../../components/Select'
import connectorService from '../../../services/connectorService'
import { AppLogo } from './NodePalette'
import { connectorCallOf, connectorKeyOf, withConnectorCall } from './connectorSteps'
import { useAppTypes } from './useAppTypes'

const dataOf = (response) => response?.data?.data ?? response?.data ?? []

/**
 * The app part of a Task step that calls a connector: which connection of the app it uses and which
 * action it runs. The input stays in the job data below, under `input`.
 */
function AppStepEditor({ step, onChange }) {
  const { t } = useTranslation('builder')
  const apps = useAppTypes()
  const [connections, setConnections] = useState(null)
  const call = connectorCallOf(step)

  useEffect(() => {
    let alive = true

    connectorService.getConnections()
      .then(response => { if (alive) setConnections(dataOf(response)) })
      .catch(() => { if (alive) setConnections([]) })

    return () => { alive = false }
  }, [])

  if (!call) return null

  // The app is kept on the step; a step made by hand or imported is known by its connection.
  const appKey = step.config?.app || connectorKeyOf(connections, call.connection)
  const app = apps.find(type => type.service === appKey)
  const definition = app?.app
  const own = (connections ?? []).filter(c => !appKey || c.connectorKey === appKey)
  const unknownConnection = call.connection && connections && !own.some(c => c.name === call.connection)
  const action = definition?.actions?.find(a => a.name === call.action)

  return (
    <>
      {app && (
        <div className="wfb-field">
          <span className="wfb-app-head"><AppLogo type={app} size={20} />{app.label}</span>
        </div>
      )}

      <div className="wfb-field">
        <label htmlFor="wfb-app-connection">{t('apps.connection')}</label>
        <Select
          id="wfb-app-connection"
          className="wfb-select"
          value={call.connection}
          onChange={e => onChange(withConnectorCall(step, { connection: e.target.value }, definition))}
        >
          <option value="">{t('apps.pickConnection')}</option>
          {unknownConnection && <option value={call.connection}>{call.connection}</option>}
          {own.map(c => <option key={c.id ?? c.name} value={c.name}>{c.name}</option>)}
        </Select>
        {connections && own.length === 0 && (
          <span className="wfb-hint">
            {t('apps.noConnection', { app: app?.label ?? appKey ?? '' })} <Link to="/settings/connectors">{t('apps.addConnection')}</Link>
          </span>
        )}
      </div>

      {definition && (
        <div className="wfb-field">
          <label htmlFor="wfb-app-action">{t('apps.action')}</label>
          <Select
            id="wfb-app-action"
            className="wfb-select"
            value={call.action}
            onChange={e => onChange(withConnectorCall(step, { action: e.target.value }, definition))}
          >
            {!action && <option value={call.action}>{call.action || t('apps.pickAction')}</option>}
            {definition.actions.map(a => <option key={a.name} value={a.name}>{a.title || a.name}</option>)}
          </Select>
          {action?.description && <span className="wfb-hint">{action.description}</span>}
        </div>
      )}
    </>
  )
}

export default AppStepEditor
