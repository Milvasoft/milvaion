import { useState, useEffect } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from './Icon'
import { reportToTour } from '../utils/tour'
import DateTimePicker from './DateTimePicker'
import workerService from '../services/workerService'
import workflowService from '../services/workflowService'
import RunInputForm from './RunInputForm'
import { toLocalDateTimeInput, localDateTimeInputToIso } from '../utils/dateUtils'
import { orderedProperties } from '../utils/schemaOrder'
import './TriggerWorkflowModal.css'

// ── helpers ──────────────────────────────────────────────────────────────────

function generateExampleFromSchema(schema) {
  if (typeof schema === 'string') {
    try { schema = JSON.parse(schema) } catch { return {} }
  }
  if (!schema?.properties) return {}
  const example = {}
  for (const [key, prop] of orderedProperties(schema)) {
    if (prop.default !== undefined) { example[key] = prop.default; continue }
    if (prop.enum?.length) { example[key] = prop.enum[0]; continue }
    switch (prop.type) {
      case 'string':
        example[key] = prop.format === 'date-time' ? new Date().toISOString()
          : prop.format === 'date' ? new Date().toISOString().split('T')[0]
          : prop.format === 'email' ? 'example@email.com'
          : prop.format === 'uri' ? 'https://example.com'
          : `<${key}>`
        break
      case 'integer': case 'number': example[key] = 0; break
      case 'boolean': example[key] = false; break
      case 'array': example[key] = []; break
      case 'object': example[key] = {}; break
      default: example[key] = null
    }
  }
  return example
}

function SchemaViewer({ schema, onGenerate }) {
  const { t } = useTranslation('components')
  const [expanded, setExpanded] = useState(false)
  let parsed = schema
  if (typeof schema === 'string') {
    try { parsed = JSON.parse(schema) } catch { return <div className="twm-schema-error">{t('triggerWorkflow.invalidSchema')}</div> }
  }
  if (!parsed?.properties) return null
  const required = parsed.required || []
  return (
    <div className="twm-schema">
      <div className="twm-schema-header">
        <Icon name="schema" size={14} />
        <span>{t('triggerWorkflow.expectedSchema')}</span>
        <button type="button" className="twm-schema-gen-btn" onClick={onGenerate} title={t('triggerWorkflow.generateExampleTitle')}>
          <Icon name="auto_fix_high" size={14} /> {t('triggerWorkflow.generateExample')}
        </button>
      </div>
      <div className="twm-schema-props">
        {orderedProperties(parsed).map(([key, prop]) => (
          <div key={key} className="twm-schema-prop">
            <span className="twm-prop-name">{key}</span>
            <span className={`twm-prop-type twm-type-${prop.type}`}>{prop.type}</span>
            {required.includes(key) && <span className="twm-prop-required">{t('triggerWorkflow.required')}</span>}
            {prop.enum && <span className="twm-prop-enum">enum: {prop.enum.join(' | ')}</span>}
            {prop.description && <span className="twm-prop-desc">{prop.description}</span>}
          </div>
        ))}
      </div>
      <button type="button" className="twm-schema-toggle" onClick={() => setExpanded(p => !p)}>
        {expanded ? t('triggerWorkflow.hideRawSchema') : t('triggerWorkflow.showRawSchema')}
      </button>
      {expanded && <pre className="twm-schema-raw">{JSON.stringify(parsed, null, 2)}</pre>}
    </div>
  )
}

SchemaViewer.propTypes = {
  schema: PropTypes.oneOfType([PropTypes.string, PropTypes.object]).isRequired,
  onGenerate: PropTypes.func.isRequired,
}

// ── main component ────────────────────────────────────────────────────────────

/**
 * Modal for triggering a workflow run with optional per-step job data.
 *
 * Props:
 *   workflowId – workflow ID to trigger
 *   onClose    – called when modal should close (optionally with error message)
 *   onSuccess  – called with (runId, executeAt) after successful trigger; executeAt is null for a run that starts now
 */
export default function TriggerWorkflowModal({ workflowId, workflow: workflowProp, onClose, onSuccess }) {
  const { t } = useTranslation('components')
  const [reason, setReason] = useState('')
  const [executeAt, setExecuteAt] = useState('')
  const [timeError, setTimeError] = useState(null)
  const [stepData, setStepData] = useState({})
  const [stepErrors, setStepErrors] = useState({})
  const [loading, setLoading] = useState(false)
  const [fetchLoading, setFetchLoading] = useState(!workflowProp)
  const [workers, setWorkers] = useState([])
  const [workflow, setWorkflow] = useState(workflowProp ?? null)
  // `{ value }` or `{ error }`; null while the workflow is loading.
  const [input, setInput] = useState(null)

  const taskSteps = (workflow?.steps || [])
    .filter(s => s.nodeType === 0 || s.nodeType == null)
    .sort((a, b) => a.order - b.order)

  useEffect(() => {
    const id = workflowProp?.id ?? workflowId
    if (!id) return

    const fetchWorkers = workerService.getAll().then(r => setWorkers(r?.data || [])).catch(() => {})

    if (workflowProp) {
      fetchWorkers
      return
    }

    setFetchLoading(true)
    Promise.all([
      workflowService.getById(id),
      workerService.getAll(),
    ]).then(([wfRes, workerRes]) => {
      setWorkflow(wfRes?.data ?? null)
      setWorkers(workerRes?.data || [])
    }).catch(() => {}).finally(() => setFetchLoading(false))
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  const getSchema = (step) => {
    if (!step.workerId || !step.jobNameInWorker) return null
    const worker = workers.find(w => w.workerId === step.workerId)
    return worker?.jobDataDefinitions?.[step.jobNameInWorker] ?? null
  }

  const handleDataChange = (stepId, value) => {
    setStepData(prev => ({ ...prev, [stepId]: value }))
    if (!value.trim()) {
      setStepErrors(prev => { const n = { ...prev }; delete n[stepId]; return n })
      return
    }
    try {
      const parsed = JSON.parse(value)

      if (parsed === null || typeof parsed !== 'object' || Array.isArray(parsed)) {
        setStepErrors(prev => ({ ...prev, [stepId]: t('triggerWorkflow.mustBeObject') }))
        return
      }

      setStepErrors(prev => { const n = { ...prev }; delete n[stepId]; return n })
    } catch {
      setStepErrors(prev => ({ ...prev, [stepId]: t('triggerWorkflow.invalidJson') }))
    }
  }

  const handleGenerateExample = (step) => {
    const schema = getSchema(step)
    if (!schema) return
    const example = generateExampleFromSchema(schema)
    handleDataChange(step.id, JSON.stringify(example, null, 2))
  }

  const hasErrors = Object.keys(stepErrors).length > 0 || !!input?.error

  const handleSubmit = async () => {
    if (hasErrors) return

    // The picker holds local time; the API takes UTC.
    const executeAtIso = localDateTimeInputToIso(executeAt)

    if (executeAtIso && new Date(executeAtIso) <= new Date()) {
      setTimeError(t('triggerWorkflow.timeInPast'))
      return
    }

    const stepJobData = {}
    Object.entries(stepData).forEach(([id, val]) => {
      if (val.trim()) stepJobData[id] = val.trim()
    })
    setLoading(true)

    let runId

    try {
      const result = await workflowService.trigger(workflow.id, reason || 'Manual trigger', stepJobData, executeAtIso, input?.value)

      if (!result?.isSuccess) {
        onClose(result?.message || t('triggerWorkflow.failed'))
        return
      }

      /*
       * The trigger command returns the run as `{ id, scheduledAt }`. A bare run id is
       * accepted too.
       */
      runId = typeof result.data === 'string' ? result.data : result.data?.id
      reportToTour(executeAtIso ? 'workflow run scheduled' : 'workflow run started')
    } catch (err) {
      console.error('Workflow trigger failed:', err)
      onClose(err.isValidationError ? err.message : t('triggerWorkflow.failed'))
      return
    } finally {
      setLoading(false)
    }

    /*
     * Outside the request's try, deliberately, and with its own handling.
     *
     * `onSuccess` used to sit inside that try, so anything the parent's handler threw was
     * caught there and reported as "Failed to trigger workflow" - a request that succeeded,
     * announced as a failure, with the real error swallowed. The request and the callback
     * are separate concerns.
     *
     * If the callback does fail, the run was still started, so the message says so rather
     * than blaming the trigger. The error itself goes to the console named for what it is.
     */
    try {
      onSuccess(runId, executeAtIso)
    } catch (err) {
      console.error('Workflow was triggered, but the page failed to handle the result:', err)
      onClose(t('triggerWorkflow.resultFailed'))
    }
  }

  return (
    <div className="modal-overlay" onClick={() => !loading && onClose()}>
      <div className="modal-content twm-modal" role="dialog" aria-modal="true" aria-label={t('triggerWorkflow.title')} onClick={e => e.stopPropagation()}>

        {/* Header */}
        <div className="modal-header">
          <h2><Icon name="play_arrow" size={22} /> {t('triggerWorkflow.title')}</h2>
          <button className="modal-close-btn" onClick={() => !loading && onClose()} disabled={loading}>
            <Icon name="close" size={20} />
          </button>
        </div>

        {/* Body */}
        <div className="modal-body twm-body" data-tour-scope="workflow.run-form">
          {fetchLoading ? (
            <div className="twm-fetch-loading"><Icon name="hourglass_empty" size={20} /> {t('common:state.loading')}</div>
          ) : (<>
          <div className="twm-field">
            <label className="twm-label">{t('triggerWorkflow.reason')}</label>
            <input
              type="text"
              className="form-input"
              placeholder={t('triggerWorkflow.reasonPlaceholder')}
              value={reason}
              onChange={e => setReason(e.target.value)}
              disabled={loading}
            />
          </div>

          <div className="twm-field">
            <label className="twm-label" htmlFor="twm-execute-at">{t('triggerWorkflow.runAt')}</label>
            <DateTimePicker
              id="twm-execute-at"
              value={executeAt}
              onChange={e => { setExecuteAt(e.target.value); setTimeError(null) }}
              min={toLocalDateTimeInput(new Date())}
              placeholder={t('dateTime.now')}
              disabled={loading}
            />
            <span className="twm-hint twm-hint--below">
              {t('triggerWorkflow.runAtHint', { timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone })}
            </span>
            {timeError && <span className="twm-error" role="alert">{timeError}</span>}
          </div>

          <div className="twm-field">
            <label className="twm-label">
              <Icon name="input" size={15} /> {t('triggerWorkflow.input')}
              <span className="twm-hint">{workflow?.inputSchema ? t('triggerWorkflow.inputChecked') : t('triggerWorkflow.inputHint')}</span>
            </label>
            {workflow && <RunInputForm schema={workflow.inputSchema ?? null} onChange={setInput} disabled={loading} />}
          </div>

          {/* Per-step data */}
          {taskSteps.length > 0 && (
            <div className="twm-steps">
              <label className="twm-label twm-steps-label">
                <Icon name="data_object" size={15} />
                {t('triggerWorkflow.stepJobData')}
                <span className="twm-hint">{t('triggerWorkflow.stepJobDataHint')}</span>
              </label>

              {taskSteps.map(step => {
                const schema = getSchema(step)
                return (
                  <div key={step.id} className="twm-step">
                    <div className="twm-step-header">
                      <span className="twm-step-order">#{step.order}</span>
                      <strong className="twm-step-name">{step.stepName}</strong>
                      {step.jobDisplayName && (
                        <span className="twm-step-job">
                          <Icon name="work" size={13} />
                          {step.jobDisplayName}
                        </span>
                      )}
                    </div>

                    {schema && (
                      <SchemaViewer
                        schema={schema}
                        onGenerate={() => handleGenerateExample(step)}
                      />
                    )}

                    <textarea
                      className={`twm-textarea${stepErrors[step.id] ? ' twm-textarea--error' : ''}`}
                      placeholder="{}"
                      value={stepData[step.id] || ''}
                      onChange={e => handleDataChange(step.id, e.target.value)}
                      rows={3}
                      disabled={loading}
                      spellCheck={false}
                    />
                    {stepErrors[step.id] && (
                      <span className="twm-error" role="alert">{stepErrors[step.id]}</span>
                    )}
                  </div>
                )
              })}
            </div>
          )}
          </>)}
        </div>

        {/* Footer */}
        <div className="modal-footer">
          <button className="wfd-btn" onClick={() => onClose()} disabled={loading}>{t('common:actions.cancel')}</button>
          <button
            className="wfd-btn wfd-btn-primary" data-tour="workflow.start-run"
            onClick={handleSubmit}
            disabled={loading || hasErrors}
          >
            {loading
              ? <><Icon name="hourglass_empty" size={16} /> {executeAt ? t('triggerWorkflow.scheduling') : t('triggerWorkflow.triggering')}</>
              : executeAt
                ? <><Icon name="schedule" size={16} /> {t('triggerWorkflow.schedule')}</>
                : <><Icon name="play_arrow" size={16} /> {t('common:actions.run')}</>}
          </button>
        </div>
      </div>
    </div>
  )
}

TriggerWorkflowModal.propTypes = {
  workflowId: PropTypes.string,
  workflow: PropTypes.object,
  onClose: PropTypes.func.isRequired,
  onSuccess: PropTypes.func.isRequired,
}
