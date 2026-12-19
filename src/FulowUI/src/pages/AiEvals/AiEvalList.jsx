import { useState, useEffect, useCallback } from 'react'
import { useNavigate } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import aiEvalService from '../../services/aiEvalService'
import aiConnectionService from '../../services/aiConnectionService'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import Modal from '../../components/Modal'
import Select from '../../components/Select'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { formatDateTimeIntl } from '../../i18n/format'
import TableActions, { ActionButton } from '../../components/TableActions'
import { METRICS, JUDGE } from './metrics'
import { ListHeader } from '../../components/ListPage'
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
  const { t } = useTranslation('ai')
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
      setError(getApiErrorMessage(err, t('evals.errors.loadDatasets')))
    } finally {
      setLoading(false)
    }
  }, [t])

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
      await showError(getApiErrorMessage(err, t('evals.errors.loadDataset')))
    }
  }

  const handleDelete = async (dataset) => {
    const confirmed = await showConfirm(t('evals.delete.message', { name: dataset.name }), t('evals.delete.title'), t('common:actions.delete'), t('common:actions.cancel'))
    if (!confirmed) return

    try {
      const response = await aiEvalService.deleteDataset(dataset.id)
      if (response?.isSuccess === false) {
        await showError(response.messages?.[0]?.message || t('evals.errors.delete'))
        return
      }
      reportToTour('eval dataset deleted')
      await load()
      await showSuccess(t('evals.toast.deleted'))
    } catch (err) {
      await showError(getApiErrorMessage(err, t('evals.errors.delete')))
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
        setFormError(response.messages?.map(m => m.message).join(' ') || t('evals.errors.save'))
        return
      }

      reportToTour('eval dataset saved')
      setShowForm(false)
      load()
      await showSuccess(editingId ? t('evals.toast.updated') : t('evals.toast.created'))
    } catch (err) {
      setFormError(getApiErrorMessage(err, t('evals.errors.save')))
    } finally {
      setSaving(false)
    }
  }

  if (loading) return <SkeletonTable rows={6} columns={5} />
  if (error) return <div className="error">{error}</div>

  return (
    <div className="page role-list ai-evals">
      <Modal {...modalProps} />

      <ListHeader
        icon="fact_check"
        title={t('evals.title')}
        meta={<span>{t('evals.datasetCount', { count: datasets.length })}</span>}
        actions={
          <button className="dtl-btn dtl-btn--primary" data-tour="ai-evals.new" onClick={() => openForm(null)}>
            <Icon name="add" size={18} />
            {t('evals.createDataset')}
          </button>
        }
      />

      <div className="mv-table-card">
        <div className="mv-table-scroll">
          <table className="mv-table">
            <thead>
              <tr>
                <th>{t('evals.columns.dataset')}</th>
                <th>{t('evals.columns.cases')}</th>
                <th>{t('evals.columns.metrics')}</th>
                <th>{t('evals.columns.lastRun')}</th>
                <th className="mv-table-actions">{t('common:fields.actions')}</th>
              </tr>
            </thead>
            <tbody>
              {datasets.length === 0 && <tr><td colSpan={5}>{t('evals.empty')}</td></tr>}
              {datasets.map(dataset => (
                <tr key={dataset.id} className="mv-table-row is-clickable" onClick={() => navigate(`/ai-evals/${dataset.id}`)}>
                  <td>
                    <span className="mv-table-primary">{dataset.name}</span>
                    {dataset.description && <span className="mv-table-muted">{dataset.description}</span>}
                  </td>
                  <td>{dataset.caseCount}</td>
                  <td>{dataset.metricCount}</td>
                  <td>{dataset.lastRunAt ? formatDateTimeIntl(dataset.lastRunAt) : t('common:state.never')}</td>
                  <td className="mv-table-actions">
                    <TableActions>
                      <ActionButton intent="edit" icon="edit" title={t('common:actions.edit')} onClick={() => openForm(dataset.id)} />
                      <ActionButton intent="danger" icon="delete" title={t('common:actions.delete')} onClick={() => handleDelete(dataset)} />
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
          <div className="form-modal" role="dialog" aria-modal="true" aria-label={editingId ? t('evals.form.editTitle') : t('evals.form.createTitle')}>
            <div className="form-modal-header">
              <h2>{editingId ? t('evals.form.editTitle') : t('evals.form.createTitle')}</h2>
              <button className="modal-close-btn" onClick={() => setShowForm(false)} aria-label={t('common:actions.close')}><Icon name="close" size={20} /></button>
            </div>

            <div className="form-modal-body" data-tour-scope="ai-evals.form">
              {formError && <div className="form-error" role="alert"><Icon name="error" size={16} /><span>{formError}</span></div>}

              <div className="form-group">
                <label htmlFor="evalName">{t('common:fields.name')} *</label>
                <input id="evalName" className="form-input" value={form.name} onChange={(e) => setField('name', e.target.value)} />
              </div>
              <div className="form-group">
                <label htmlFor="evalDescription">{t('common:fields.description')}</label>
                <input id="evalDescription" className="form-input" value={form.description} onChange={(e) => setField('description', e.target.value)} />
              </div>

              <h3>{t('evals.form.cases')}</h3>
              {form.cases.map((item, i) => (
                <div className="ai-evals-item" key={i}>
                  <div className="ai-evals-item-head">
                    <input className="form-input" aria-label={t('evals.form.caseName', { number: i + 1 })} placeholder={t('evals.form.caseNumber', { number: i + 1 })} value={item.name} onChange={(e) => setItem('cases', i, 'name', e.target.value)} />
                    <ActionButton intent="danger" icon="delete" title={t('evals.form.removeCase', { number: i + 1 })} onClick={() => removeItem('cases', i)} />
                  </div>
                  <label>{t('evals.form.input')} *<textarea className="form-input" rows={3} value={item.input} onChange={(e) => setItem('cases', i, 'input', e.target.value)} /></label>
                  <label>{t('evals.form.expected')}<textarea className="form-input" rows={2} value={item.expected} onChange={(e) => setItem('cases', i, 'expected', e.target.value)} /></label>
                </div>
              ))}
              <button className="btn-cancel" data-tour="ai-evals.add-case" onClick={() => addItem('cases', emptyCase())}>{t('evals.form.addCase')}</button>

              <h3><InfoTip text={t('evals.form.metricsHint')} />{t('evals.form.metrics')}</h3>
              {form.metrics.map((metric, i) => {
                const type = Number(metric.type)
                return (
                  <div className="ai-evals-item" key={i}>
                    <div className="ai-evals-item-head">
                      <Select className="form-input" aria-label={t('evals.form.metric', { number: i + 1 })} value={type} onChange={(e) => setItem('metrics', i, 'type', Number(e.target.value))}>
                        {METRICS.map(m => <option key={m.value} value={m.value}>{m.label}</option>)}
                      </Select>
                      <ActionButton intent="danger" icon="delete" title={t('evals.form.removeMetric', { number: i + 1 })} onClick={() => removeItem('metrics', i)} />
                    </div>
                    {type === LENGTH ? (
                      <div className="ai-evals-pair">
                        <label>{t('evals.form.shortest')}<input type="number" min="0" className="form-input" value={metric.min} onChange={(e) => setItem('metrics', i, 'min', e.target.value)} /></label>
                        <label>{t('evals.form.longest')}<input type="number" min="0" className="form-input" value={metric.max} onChange={(e) => setItem('metrics', i, 'max', e.target.value)} /></label>
                      </div>
                    ) : (
                      <label>{METRICS[type].valueLabel}<textarea className="form-input" rows={type === CONTAINS || type === REGEX ? 1 : 4} spellCheck={false} value={metric.value} onChange={(e) => setItem('metrics', i, 'value', e.target.value)} /></label>
                    )}
                    {(type === CONTAINS || type === REGEX) && (
                      <label className="ai-evals-check">
                        <input type="checkbox" checked={metric.ignoreCase} onChange={(e) => setItem('metrics', i, 'ignoreCase', e.target.checked)} />
                        <span>{t('evals.form.ignoreCase')}</span>
                      </label>
                    )}
                    {type === JUDGE && (
                      <>
                        <div className="ai-evals-pair">
                          <label>{t('evals.form.aiConnection')} *
                            <Select className="form-input" value={metric.connectionId} onChange={(e) => setItem('metrics', i, 'connectionId', e.target.value)}>
                              <option value="">{t('evals.form.choose')}</option>
                              {connections.map(c => <option key={c.id} value={c.id}>{c.name}</option>)}
                            </Select>
                          </label>
                          <label>{t('evals.form.model')}<input className="form-input" placeholder={t('evals.form.modelPlaceholder')} value={metric.model} onChange={(e) => setItem('metrics', i, 'model', e.target.value)} /></label>
                          <label>{t('evals.form.lowestRating')}<input type="number" min="1" max="5" className="form-input" placeholder="4" value={metric.min} onChange={(e) => setItem('metrics', i, 'min', e.target.value)} /></label>
                        </div>
                        <p className="field-hint">{t('evals.form.judgeHint')}</p>
                      </>
                    )}
                  </div>
                )
              })}
              <button className="btn-cancel" data-tour="ai-evals.add-metric" onClick={() => addItem('metrics', { ...emptyMetric(), connectionId: connections.find(c => c.isDefault)?.id ?? '' })}>{t('evals.form.addMetric')}</button>
            </div>

            <div className="form-modal-footer">
              <button className="btn-cancel" onClick={() => setShowForm(false)}>{t('common:actions.cancel')}</button>
              <button className="btn-submit" data-tour="ai-evals.save" onClick={handleSubmit} disabled={saving}>{saving ? t('common:state.saving') : t('evals.form.save')}</button>
            </div>
          </div>
        </div>
      )}
    </div>
  )
}

export default AiEvalList
