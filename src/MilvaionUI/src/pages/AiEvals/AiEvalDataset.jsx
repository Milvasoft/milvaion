import { useState, useEffect, useCallback } from 'react'
import { Link, useParams, useSearchParams } from 'react-router-dom'
import PropTypes from 'prop-types'
import aiEvalService from '../../services/aiEvalService'
import aiConnectionService from '../../services/aiConnectionService'
import Icon from '../../components/Icon'
import Modal from '../../components/Modal'
import Select from '../../components/Select'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import TableActions, { ActionButton } from '../../components/TableActions'
import { METRICS, JUDGE } from './metrics'
import '../UserManagement/RoleList.css'
import './AiEvals.css'

// Values of AiEvalRunStatus on the API.
const STATUSES = ['Queued', 'Running', 'Completed', 'Failed', 'Cancelled']
const isActive = (status) => status < 2

const MAX_VARIANTS = 6
const emptyVariant = (n) => ({ name: `Variant ${n}`, connectionId: '', model: '', systemPrompt: '', prompt: '{{input}}', maxTokens: 2048 })

const percent = (rate) => (rate === null || rate === undefined ? '-' : `${Math.round(rate * 100)}%`)
const formatCost = (cost) => (cost === null || cost === undefined ? 'Unknown' : Number(cost).toLocaleString(undefined, { maximumFractionDigits: 6 }))

// Answers are plain text: a model wrote them, so they are not treated as markup.
function Answer({ result, metrics }) {
  if (!result) return <span className="mv-table-muted">Not yet</span>
  if (result.error) return <span className="ai-evals-failed">{result.error}</span>

  return (
    <details className="ai-evals-answer">
      <summary>
        <Icon name={result.passed ? 'check_circle' : 'cancel'} size={16} className={result.passed ? 'ai-evals-passed' : 'ai-evals-failed'} />
        <span>{result.passed ? 'Passed' : 'Not passed'}</span>
      </summary>
      <pre>{result.output}</pre>
      <ul>
        {metrics.map((metric, i) => {
          const score = result.scores[i]
          return (
            <li key={i} className={score?.passed ? 'ai-evals-passed' : 'ai-evals-failed'}>
              {METRICS[metric.type]?.label}{score?.rating ? ` ${score.rating}/5` : ''}: {score?.passed ? 'passed' : 'not passed'}
              {score?.detail && <span className="mv-table-muted">{score.detail}</span>}
            </li>
          )
        })}
      </ul>
    </details>
  )
}

Answer.propTypes = { result: PropTypes.object, metrics: PropTypes.array.isRequired }

function Comparison({ run }) {
  const rows = [
    { label: 'Passed', value: v => `${v.passed} of ${run.cases.length}` },
    ...run.metrics.flatMap((metric, i) => [
      { label: METRICS[metric.type]?.label, value: v => percent(v.metricPassRates[i]) },
      ...(metric.type === JUDGE ? [{ label: 'Average rating', value: v => v.averageRatings[i]?.toFixed(1) ?? '-' }] : [])
    ]),
    { label: 'Failed calls', value: v => v.errors },
    { label: 'Cost without judges', value: v => `${formatCost(v.cost)}${v.unknownCostCalls > 0 && v.cost !== null ? ` (${v.unknownCostCalls} unknown)` : ''}` },
    { label: 'Average duration', value: v => (v.averageDurationMs === null ? '-' : `${(v.averageDurationMs / 1000).toFixed(1)} s`) }
  ]

  return (
    <>
      <div className="mv-table-card">
        <div className="mv-table-scroll">
          <table className="mv-table ai-evals-compare">
            <thead>
              <tr>
                <th></th>
                {run.variants.map((v, i) => (
                  <th key={i}>{v.variant.name}<span className="mv-table-muted">{v.connectionName || 'Deleted connection'}{v.variant.model ? ` · ${v.variant.model}` : ''}</span></th>
                ))}
              </tr>
            </thead>
            <tbody>
              {rows.map((row, r) => (
                <tr key={r}>
                  <td>{row.label}</td>
                  {run.variants.map((v, i) => <td key={i} className="ai-evals-number">{row.value(v)}</td>)}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </div>

      <h2>Answers</h2>
      <div className="mv-table-card">
        <div className="mv-table-scroll">
          <table className="mv-table ai-evals-compare">
            <thead>
              <tr>
                <th>Case</th>
                {run.variants.map((v, i) => <th key={i}>{v.variant.name}</th>)}
              </tr>
            </thead>
            <tbody>
              {run.cases.map((item, c) => (
                <tr key={c}>
                  <td>
                    <span className="mv-table-primary">{item.name || `Case ${c + 1}`}</span>
                    <span className="mv-table-muted ai-evals-input">{item.input}</span>
                  </td>
                  {run.variants.map((_, i) => <td key={i}><Answer result={run.results.find(r => r.caseIndex === c && r.variantIndex === i)} metrics={run.metrics} /></td>)}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </div>

      <h2>Prompts</h2>
      {run.variants.map((v, i) => (
        <details key={i} className="ai-evals-prompt">
          <summary>{v.variant.name}</summary>
          {v.variant.systemPrompt && <pre>{v.variant.systemPrompt}</pre>}
          <pre>{v.variant.prompt}</pre>
        </details>
      ))}
    </>
  )
}

Comparison.propTypes = { run: PropTypes.object.isRequired }

function AiEvalDataset() {
  const { id } = useParams()
  const [searchParams, setSearchParams] = useSearchParams()
  const runId = searchParams.get('run')
  const [dataset, setDataset] = useState(null)
  const [runs, setRuns] = useState([])
  const [run, setRun] = useState(null)
  const [connections, setConnections] = useState([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const [showForm, setShowForm] = useState(false)
  const [form, setForm] = useState({ name: '', variants: [] })
  const [starting, setStarting] = useState(false)
  const [formError, setFormError] = useState('')

  const { modalProps, showConfirm, showError } = useModal()

  const load = useCallback(async () => {
    try {
      const [runList, detail] = await Promise.all([aiEvalService.getRuns(id), runId ? aiEvalService.getRun(runId) : null])

      setRuns(runList?.data || [])
      setRun(detail?.isSuccess === false ? null : detail?.data || null)
      setError(null)
    } catch (err) {
      setError(getApiErrorMessage(err, 'Failed to load the runs'))
    } finally {
      setLoading(false)
    }
  }, [id, runId])

  useEffect(() => {
    load()
  }, [load])

  useEffect(() => {
    aiEvalService.getDataset(id)
      .then(response => setDataset(response?.data || null))
      .catch(() => setDataset(null))
  }, [id])

  // Only while something is going on.
  const active = runs.some(r => isActive(r.status))
  useEffect(() => {
    if (!active) return undefined
    const timer = setInterval(load, 3000)
    return () => clearInterval(timer)
  }, [active, load])

  const openForm = () => {
    setForm({ name: `Run ${runs.length + 1}`, variants: run ? run.variants.map(v => ({ ...v.variant, model: v.variant.model || '', systemPrompt: v.variant.systemPrompt || '' })) : [emptyVariant(1), emptyVariant(2)] })
    setFormError('')
    setShowForm(true)
    aiConnectionService.getAll()
      .then(response => setConnections(response?.data?.data || response?.data || []))
      .catch(() => setConnections([]))
  }

  const setVariant = (index, field, value) => setForm(prev => ({ ...prev, variants: prev.variants.map((v, i) => (i === index ? { ...v, [field]: value } : v)) }))

  const handleStart = async () => {
    if (form.variants.some(v => !v.connectionId)) {
      setFormError('Choose an AI connection for every variant.')
      return
    }

    setStarting(true)
    setFormError('')

    try {
      const response = await aiEvalService.startRun({
        datasetId: id,
        name: form.name.trim(),
        variants: form.variants.map(v => ({ ...v, model: v.model?.trim() || null, systemPrompt: v.systemPrompt || null, maxTokens: Number(v.maxTokens) }))
      })

      if (response?.isSuccess === false) {
        setFormError(response.messages?.map(m => m.message).join(' ') || 'The run could not be started.')
        return
      }

      setShowForm(false)
      setSearchParams({ run: response.data })
      load()
    } catch (err) {
      setFormError(getApiErrorMessage(err, 'The run could not be started.'))
    } finally {
      setStarting(false)
    }
  }

  const change = async (call, message) => {
    try {
      const response = await call()
      if (response?.isSuccess === false) await showError(response.messages?.[0]?.message || message)
      await load()
    } catch (err) {
      await showError(getApiErrorMessage(err, message))
    }
  }

  const handleDelete = async (item) => {
    const confirmed = await showConfirm(`The run "${item.name}" and its answers will be deleted. Recorded usage is kept.`, 'Delete Run', 'Delete', 'Cancel')
    if (!confirmed) return

    if (item.id === runId) setSearchParams({})
    await change(() => aiEvalService.deleteRun(item.id), 'Failed to delete the run.')
  }

  if (loading) return <SkeletonTable rows={6} columns={5} />
  if (error) return <div className="error">{error}</div>

  const calls = (dataset?.cases.length || 0) * form.variants.length * (1 + (dataset?.metrics.filter(m => m.type === JUDGE).length || 0))

  return (
    <div className="page role-list ai-evals">
      <Modal {...modalProps} />

      <div className="page-header">
        <h1>
          <Link to="/ai-evals" aria-label="Back to the datasets"><Icon name="arrow_back" size={24} /></Link>
          <span>{dataset?.name || 'Dataset'}</span>
        </h1>
        <button className="create-btn" onClick={openForm} disabled={!dataset}>
          <Icon name="play_arrow" size={18} />
          <span>New Run</span>
        </button>
      </div>

      <div className="mv-table-card">
        <div className="mv-table-scroll">
          <table className="mv-table">
            <thead>
              <tr>
                <th>Run</th>
                <th>Status</th>
                <th>Answers</th>
                <th>Started</th>
                <th className="mv-table-actions">Actions</th>
              </tr>
            </thead>
            <tbody>
              {runs.length === 0 && <tr><td colSpan={5}>No runs.</td></tr>}
              {runs.map(item => (
                <tr key={item.id} className={`mv-table-row is-clickable${item.id === runId ? ' ai-evals-selected' : ''}`} onClick={() => setSearchParams({ run: item.id })}>
                  <td><span className="mv-table-primary">{item.name}</span><span className="mv-table-muted">{item.createdBy}</span></td>
                  <td>{STATUSES[item.status]}</td>
                  <td className="ai-evals-number">{item.done} of {item.total}</td>
                  <td>{new Date(item.createdAt).toLocaleString()}</td>
                  <td className="mv-table-actions">
                    <TableActions>
                      {isActive(item.status) && <ActionButton intent="danger" icon="stop" title="Cancel" onClick={() => change(() => aiEvalService.cancelRun(item.id), 'Failed to cancel the run.')} />}
                      <ActionButton intent="danger" icon="delete" title="Delete" onClick={() => handleDelete(item)} />
                    </TableActions>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </div>

      {run && (
        <>
          <h2>{run.name}</h2>
          {run.error && <div className="form-error"><Icon name="error" size={16} /><span>{run.error}</span></div>}
          <Comparison run={run} />
        </>
      )}

      {showForm && (
        <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) setShowForm(false) }}>
          <div className="form-modal">
            <div className="form-modal-header">
              <h2>New Run</h2>
              <button className="modal-close-btn" onClick={() => setShowForm(false)} aria-label="Close"><Icon name="close" size={20} /></button>
            </div>

            <div className="form-modal-body">
              {formError && <div className="form-error"><Icon name="error" size={16} /><span>{formError}</span></div>}

              <div className="form-group">
                <label htmlFor="runName">Name *</label>
                <input id="runName" className="form-input" value={form.name} onChange={(e) => setForm(prev => ({ ...prev, name: e.target.value }))} />
              </div>

              {form.variants.map((variant, i) => (
                <div className="ai-evals-item" key={i}>
                  <div className="ai-evals-item-head">
                    <input className="form-input" aria-label={`Name of variant ${i + 1}`} value={variant.name} onChange={(e) => setVariant(i, 'name', e.target.value)} />
                    <ActionButton intent="danger" icon="delete" title={`Remove variant ${i + 1}`} onClick={() => setForm(prev => ({ ...prev, variants: prev.variants.filter((_, n) => n !== i) }))} />
                  </div>
                  <div className="ai-evals-pair">
                    <label>AI connection *
                      <Select className="form-input" value={variant.connectionId} onChange={(e) => setVariant(i, 'connectionId', e.target.value)}>
                        <option value="">Choose</option>
                        {connections.map(c => <option key={c.id} value={c.id}>{c.name}</option>)}
                      </Select>
                    </label>
                    <label>Model<input className="form-input" placeholder="Default of the connection" value={variant.model} onChange={(e) => setVariant(i, 'model', e.target.value)} /></label>
                    <label>Output tokens<input type="number" min="1" className="form-input" value={variant.maxTokens} onChange={(e) => setVariant(i, 'maxTokens', e.target.value)} /></label>
                  </div>
                  <label>System prompt<textarea className="form-input" rows={2} value={variant.systemPrompt} onChange={(e) => setVariant(i, 'systemPrompt', e.target.value)} /></label>
                  <label>Prompt * ({'{{input}}'} is the input of the case)<textarea className="form-input" rows={4} value={variant.prompt} onChange={(e) => setVariant(i, 'prompt', e.target.value)} /></label>
                </div>
              ))}
              {form.variants.length < MAX_VARIANTS && <button className="btn-cancel" onClick={() => setForm(prev => ({ ...prev, variants: [...prev.variants, emptyVariant(prev.variants.length + 1)] }))}>Add variant</button>}
            </div>

            <div className="form-modal-footer">
              <span className="field-hint">{calls} calls. They count as usage and are subject to budgets.</span>
              <button className="btn-cancel" onClick={() => setShowForm(false)}>Cancel</button>
              <button className="btn-submit" onClick={handleStart} disabled={starting}>{starting ? 'Starting...' : 'Start'}</button>
            </div>
          </div>
        </div>
      )}
    </div>
  )
}

export default AiEvalDataset
