import { useEffect, useMemo, useRef, useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'
import AppView from './AppView'

const MAX_LOGS = 200

/**
 * The live preview of a code component next to its editor: the code as it is being written, in the same sandboxed frame
 * visitors get, with what it writes to the console. Runs and data go through the saved app, like the designer's preview.
 */
export default function CodePreview({ component, client }) {
  const { t, i18n } = useTranslation('apps')
  const [code, setCode] = useState(component.code ?? '')
  const [round, setRound] = useState(0)
  const [logs, setLogs] = useState([])
  const list = useRef(null)

  // Reload the frame when typing stops, not on every key.
  useEffect(() => {
    const timer = setTimeout(() => setCode(component.code ?? ''), 500)

    return () => clearTimeout(timer)
  }, [component.code])

  const { source, workflowId, actions, height, path, waitForResult, timeoutSeconds, id } = component

  const page = useMemo(() => ({
    definition: { components: [{ id, type: 'code', code, source, workflowId, actions, height, path, waitForResult, timeoutSeconds, width: 12 }] },
    schemas: {},
  }), [id, code, source, workflowId, actions, height, path, waitForResult, timeoutSeconds])

  useEffect(() => {
    setLogs([])
  }, [code, round])

  useEffect(() => {
    if (list.current) list.current.scrollTop = list.current.scrollHeight
  }, [logs])

  const onLog = (entry) => setLogs(prev => [...prev.slice(-(MAX_LOGS - 1)), { ...entry, at: new Date() }])

  return (
    <div className="ad-code-preview">
      <div className="ad-code-preview-head">
        <strong><Icon name="visibility" size={16} /> {t('codeEditor.preview')}</strong>
        <span className="ad-muted">{t('codeEditor.previewNote')}</span>
        <button type="button" className="code-editor-bar-btn" onClick={() => setRound(r => r + 1)} title={t('codeEditor.reload')} aria-label={t('codeEditor.reload')}>
          <Icon name="refresh" size={15} />
        </button>
      </div>
      <div className="ad-code-preview-page">
        <AppView key={round} page={page} client={client} onLog={onLog} />
      </div>
      <div className="ad-code-console">
        <div className="ad-code-preview-head">
          <strong><Icon name="terminal" size={16} /> {t('codeEditor.console')}</strong>
          <span className="ad-muted">{logs.length > 0 ? logs.length : ''}</span>
          <button type="button" className="code-editor-bar-btn" onClick={() => setLogs([])} disabled={logs.length === 0}>{t('codeEditor.clear')}</button>
        </div>
        <ol ref={list} className="ad-code-logs" aria-live="polite">
          {logs.length === 0 && <li className="ad-muted">{t('codeEditor.noLogs')}</li>}
          {logs.map((log, i) => (
            <li key={i} className={`ad-code-log ad-code-log--${log.level}`}>
              <time>{log.at.toLocaleTimeString(i18n.language)}</time>
              <span>{log.text}</span>
            </li>
          ))}
        </ol>
      </div>
    </div>
  )
}

CodePreview.propTypes = {
  component: PropTypes.object.isRequired,
  client: PropTypes.shape({ run: PropTypes.func, result: PropTypes.func, data: PropTypes.func }).isRequired,
}
