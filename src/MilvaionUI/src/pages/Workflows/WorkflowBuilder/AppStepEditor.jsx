import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router-dom'
import Select from '../../../components/Select'
import InfoTip from '../../../components/InfoTip'
import JobDataPanel from '../../../components/JobDataForm'
import connectorService from '../../../services/connectorService'
import InputEditor from './InputEditor'
import FieldDropZone from './FieldDropZone'
import { AppLogo } from './NodePalette'
import { connectorCallOf, connectorKeyOf, httpWorkerOf, withConnectorCall, withConnectorInput } from './connectorSteps'
import { inlineTaskOf, withInlineTask } from './inlineTasks'
import { useAppTypes } from './useAppTypes'

const dataOf = (response) => response?.data?.data ?? response?.data ?? []

/**
 * A Task step that calls a connector, as its user sees it: the app, which connection it uses, which action
 * it runs and that action's inputs. The worker and the HTTP job underneath are not shown: the step picks
 * the worker that runs app calls by itself, and says so only when there is none.
 */
function AppStepEditor({ step, onChange, workers = [], context }) {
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

  // The worker is chosen for the user: the first online one that runs app calls.
  const task = inlineTaskOf(step)
  const httpWorker = httpWorkerOf(workers)
  const workerMissing = !task?.workerId && !httpWorker

  useEffect(() => {
    if (call && task && !task.workerId && httpWorker) onChange(withInlineTask(step, { workerId: httpWorker }))
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [httpWorker, task?.workerId])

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
          <label htmlFor="wfb-app-action"><InfoTip text={action?.description} />{t('apps.action')}</label>
          <Select
            id="wfb-app-action"
            className="wfb-select"
            value={call.action}
            onChange={e => onChange(withConnectorCall(step, { action: e.target.value }, definition))}
          >
            {!action && <option value={call.action}>{call.action || t('apps.pickAction')}</option>}
            {definition.actions.map(a => <option key={a.name} value={a.name}>{a.title || a.name}</option>)}
          </Select>
        </div>
      )}

      {/* The action's inputs, a form from its input schema; JSON for expressions too long for a field. */}
      <FieldDropZone className="wfb-field">
        <label><InfoTip text={t('apps.inputsHint')} />{t('apps.inputs')}</label>
        <JobDataPanel
          schema={action?.inputSchema}
          value={JSON.stringify(call.input, null, 2)}
          onChange={text => {
            try { onChange(withConnectorInput(step, JSON.parse(text))) } catch { /* the JSON view reports it */ }
          }}
          jobName={action?.title || call.action}
          jsonView={(
            <InputEditor
              text={JSON.stringify(call.input, null, 2)}
              onChange={text => {
                try { onChange(withConnectorInput(step, JSON.parse(text))) } catch { /* kept until it parses */ }
              }}
              context={context}
            />
          )}
        />
      </FieldDropZone>

      {workerMissing && <span className="wfb-data-note wfb-data-note--problem">{t('apps.noWorker')}</span>}
    </>
  )
}

export default AppStepEditor
