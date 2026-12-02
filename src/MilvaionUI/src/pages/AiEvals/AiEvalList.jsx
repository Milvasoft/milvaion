import { useState, useEffect, useCallback } from 'react'
import { useNavigate } from 'react-router-dom'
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
// Shared list-page styling (header, table, form modal) lives in RoleList.css, scoped under .role-list.
import '../UserManagement/RoleList.css'
import './AiEvals.css'

const CONTAINS = 0
const REGEX = 1
const LENGTH = 2

const emptyCase = () => ({ name: '', input: '', expected: '' })
const emptyMetric = () => ({ type: CONTAINS, value: '', ignoreCase: false, min: '', max: '', connectionId: '', model: '' })
const emptyForm = () => ({ name: '', description: '', cases: [emptyCase()], metrics: [emptyMetric()] })

const toNumber = (text) => (text === '' || text === null || text === undefined ? null : Number(text))

function AiEvalList() {
  const navigate = useNavigate()
  const [datasets, setDatasets] = useState([])
  const [connections, setConnections] = useState([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const [showForm, setShowForm] = useState(false)
  const [editingId, setEditingId] = useState(null)
  const [form, setForm] = useState(emptyForm())
  const [saving, setSaving] = useState(false)
  const [formError, setFormError] = useState('')

  const { modalProps, showConfirm, showSuccess, showError } = useModal()

  const load = useCallback(async () => {
    try {
      setError(null)
      const response = await aiEvalService.getDatasets()
      setDatasets(response?.data || [])
    } catch (err) {
      setError(getApiErrorMessage(err, 'Failed to load the datasets'))
    } finally {
      setLoading(false)
    }
  }, [])

  useEffect(() => {
    load()
  }, [load])

  const setField = (field, value) => setForm(prev => ({ ...prev, [field]: value }))
  const setItem = (list, index, field, value) => setForm(prev => ({ ...prev, [list]: prev[list].map((item, i) => (i === index ? { ...item, [field]: value } : item)) }))
  const addItem = (list, item) => setForm(prev => ({ ...prev, [list]: [...prev[list], item] }))
  const removeItem = (list, index) => setForm(prev => ({ ...prev, [list]: prev[list].filter((_, i) => i !== index) }))

  const openForm = async (datasetId) => {
    setFormError('')
    aiConnectionService.getAll()
      .then(response => setConnections(response?.data?.data || response?.data || []))
      .catch(() => setConnections([]))

    if (!datasetId) {
      setEditingId(null)
      setForm(emptyForm())
      setShowForm(true)
      return
    }

    try {
      const response = await aiEvalService.getDataset(datasetId)
      const dataset = response.data

      setEditingId(datasetId)
      setForm({
        name: dataset.name,
        description: dataset.description || '',
        cases: dataset.cases.map(c => ({ name: c.name || '', input: c.input || '', expected: c.expected || '' })),
        metrics: dataset.metrics.map(m => ({ ...emptyMetric(), ...m, value: m.value || '', min: m.min ?? '', max: m.max ?? '', connectionId: m.connectionId || '', model: m.model || '' }))
      })
      setShowForm(true)
    } catch (err) {
      await showError(getApiErrorMessage(err, 'Failed to load the dataset.'))
    }
  }

  const handleDelete = async (dataset) => {
    const confirmed = await showConfirm(`The dataset "${dataset.name}" and its runs will be deleted. Recorded usage is kept.`, 'Delete Dataset', 'Delete', 'Cancel')
    if (!confirmed) return

    try {
      const response = await aiEvalService.deleteDataset(dataset.id)
      if (response?.isSuccess === false) {
        await showError(response.messages?.[0]?.message || 'Failed to delete the dataset.')
        return
      }
      await load()
      await showSuccess('Dataset deleted')
    } catch (err) {
      await showError(getApiErrorMessage(err, 'Failed to delete the dataset.'))
    }
  }

  const handleSubmit = async () => {
    setSaving(true)
    setFormError('')

    const payload = {
      name: form.name.trim(),
      description: form.description.trim() || null,
      cases: form.cases.map(c => ({ name: c.name.trim() || null, input: c.input, expected: c.expected || null })),
      metrics: form.metrics.map(m => ({
        type: Number(m.type),
        value: m.value || null,
        ignoreCase: m.ignoreCase,
        min: toNumber(m.min),
        max: toNumber(m.max),
        connectionId: Number(m.type) === JUDGE ? (m.connectionId || null) : null,
        model: m.model?.trim() || null
      }))
    }

    try {
      const response = editingId ? await aiEvalService.updateDataset(editingId, payload) : await aiEvalService.createDataset(payload)

      if (response?.isSuccess === false) {
        setFormError(response.messages?.map(m => m.message).join(' ') || 'Failed to save the dataset.')
        return
      }

      setShowForm(false)
      load()
      await showSuccess(editingId ? 'Dataset updated' : 'Dataset created')
    } catch (err) {
      setFormError(getApiErrorMessage(err, 'Failed to save the dataset.'))
    } finally {
      setSaving(false)
    }
  }

  if (loading) return <SkeletonTable rows={6} columns={5} />
  if (error) return <div className="error">{error}</div>

  return (
    <div className="page role-list ai-evals">
      <Modal {...modalProps} />

      <div className="page-header">
        <h1>
          <Icon name="fact_check" size={28} />
          <span>AI Evaluations</span>
        </h1>
        <button className="create-btn" onClick={() => openForm(null)}>
          <Icon name="add" size={18} />
          <span>Create Dataset</span>
        </button>
      </div>

      <div className="mv-table-card">
        <div className="mv-table-scroll">
          <table className="mv-table">
            <thead>
              <tr>
                <th>Dataset</th>
                <th>Cases</th>
                <th>Metrics</th>
                <th>Last run</th>
                <th className="mv-table-actions">Actions</th>
              </tr>
            </thead>
            <tbody>
              {datasets.length === 0 && <tr><td colSpan={5}>No datasets. Create one with a few inputs and what a good answer must fulfil.</td></tr>}
              {datasets.map(dataset => (
                <tr key={dataset.id} className="mv-table-row is-clickable" onClick={() => navigate(`/ai-evals/${dataset.id}`)}>
                  <td>
                    <span className="mv-table-primary">{dataset.name}</span>
                    {dataset.description && <span className="mv-table-muted">{dataset.description}</span>}
                  </td>
                  <td>{dataset.caseCount}</td>
                  <td>{dataset.metricCount}</td>
                  <td>{dataset.lastRunAt ? new Date(dataset.lastRunAt).toLocaleString() : 'Never'}</td>
                  <td className="mv-table-actions">
                    <TableActions>
                      <ActionButton intent="edit" icon="edit" title="Edit" onClick={() => openForm(dataset.id)} />
                      <ActionButton intent="danger" icon="delete" title="Delete" onClick={() => handleDelete(dataset)} />
                    </TableActions>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </div>

      {showForm && (
        <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) setShowForm(false) }}>
          <div className="form-modal">
            <div className="form-modal-header">
              <h2>{editingId ? 'Edit Dataset' : 'Create Dataset'}</h2>
              <button className="modal-close-btn" onClick={() => setShowForm(false)} aria-label="Close"><Icon name="close" size={20} /></button>
            </div>

            <div className="form-modal-body">
              {formError && <div className="form-error"><Icon name="error" size={16} /><span>{formError}</span></div>}

              <div className="form-group">
                <label htmlFor="evalName">Name *</label>
                <input id="evalName" className="form-input" value={form.name} onChange={(e) => setField('name', e.target.value)} />
              </div>
              <div className="form-group">
                <label htmlFor="evalDescription">Description</label>
                <input id="evalDescription" className="form-input" value={form.description} onChange={(e) => setField('description', e.target.value)} />
              </div>

              <h3>Cases</h3>
              {form.cases.map((item, i) => (
                <div className="ai-evals-item" key={i}>
                  <div className="ai-evals-item-head">
                    <input className="form-input" aria-label={`Name of case ${i + 1}`} placeholder={`Case ${i + 1}`} value={item.name} onChange={(e) => setItem('cases', i, 'name', e.target.value)} />
                    <ActionButton intent="danger" icon="delete" title={`Remove case ${i + 1}`} onClick={() => removeItem('cases', i)} />
                  </div>
                  <label>Input *<textarea className="form-input" rows={3} value={item.input} onChange={(e) => setItem('cases', i, 'input', e.target.value)} /></label>
                  <label>Expected<textarea className="form-input" rows={2} value={item.expected} onChange={(e) => setItem('cases', i, 'expected', e.target.value)} /></label>
                </div>
              ))}
              <button className="btn-cancel" onClick={() => addItem('cases', emptyCase())}>Add case</button>

              <h3>Metrics</h3>
              <p className="field-hint">An answer passes when every metric passes.</p>
              {form.metrics.map((metric, i) => {
                const type = Number(metric.type)
                return (
                  <div className="ai-evals-item" key={i}>
                    <div className="ai-evals-item-head">
                      <Select className="form-input" aria-label={`Metric ${i + 1}`} value={type} onChange={(e) => setItem('metrics', i, 'type', Number(e.target.value))}>
                        {METRICS.map(m => <option key={m.value} value={m.value}>{m.label}</option>)}
                      </Select>
                      <ActionButton intent="danger" icon="delete" title={`Remove metric ${i + 1}`} onClick={() => removeItem('metrics', i)} />
                    </div>
                    {type === LENGTH ? (
                      <div className="ai-evals-pair">
                        <label>Shortest<input type="number" min="0" className="form-input" value={metric.min} onChange={(e) => setItem('metrics', i, 'min', e.target.value)} /></label>
                        <label>Longest<input type="number" min="0" className="form-input" value={metric.max} onChange={(e) => setItem('metrics', i, 'max', e.target.value)} /></label>
                      </div>
                    ) : (
                      <label>{METRICS[type].valueLabel}<textarea className="form-input" rows={type === CONTAINS || type === REGEX ? 1 : 4} spellCheck={false} value={metric.value} onChange={(e) => setItem('metrics', i, 'value', e.target.value)} /></label>
                    )}
                    {(type === CONTAINS || type === REGEX) && (
                      <label className="ai-evals-check">
                        <input type="checkbox" checked={metric.ignoreCase} onChange={(e) => setItem('metrics', i, 'ignoreCase', e.target.checked)} />
                        <span>Ignore upper and lower case</span>
                      </label>
                    )}
                    {type === JUDGE && (
                      <>
                        <div className="ai-evals-pair">
                          <label>AI connection *
                            <Select className="form-input" value={metric.connectionId} onChange={(e) => setItem('metrics', i, 'connectionId', e.target.value)}>
                              <option value="">Choose</option>
                              {connections.map(c => <option key={c.id} value={c.id}>{c.name}</option>)}
                            </Select>
                          </label>
                          <label>Model<input className="form-input" placeholder="Default of the connection" value={metric.model} onChange={(e) => setItem('metrics', i, 'model', e.target.value)} /></label>
                          <label>Lowest rating that passes<input type="number" min="1" max="5" className="form-input" placeholder="4" value={metric.min} onChange={(e) => setItem('metrics', i, 'min', e.target.value)} /></label>
                        </div>
                        <p className="field-hint">The judge reads the answer and can be talked into a good rating by it. Do not use it as the only metric for input you do not control.</p>
                      </>
                    )}
                  </div>
                )
              })}
              <button className="btn-cancel" onClick={() => addItem('metrics', emptyMetric())}>Add metric</button>
            </div>

            <div className="form-modal-footer">
              <button className="btn-cancel" onClick={() => setShowForm(false)}>Cancel</button>
              <button className="btn-submit" onClick={handleSubmit} disabled={saving}>{saving ? 'Saving...' : 'Save Dataset'}</button>
            </div>
          </div>
        </div>
      )}
    </div>
  )
}

export default AiEvalList
