import { useState, useEffect, useCallback } from 'react'
import { useParams, useSearchParams } from 'react-router-dom'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import aiEvalService from '../../services/aiEvalService'
import aiConnectionService from '../../services/aiConnectionService'
import Icon from '../../components/Icon'
import DetailHeader, { DetailBadge } from '../../components/DetailHeader'
import Modal from '../../components/Modal'
import Select from '../../components/Select'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { formatDateTimeIntl, formatNumber, formatPercent } from '../../i18n/format'
import { t as translate } from '../../i18n'
import { formatCost } from '../AiUsage/aiUsageFormat'
import TableActions, { ActionButton } from '../../components/TableActions'
import { METRICS, JUDGE } from './metrics'
import '../UserManagement/RoleList.css'
import './AiEvals.css'

// Values of AiEvalRunStatus on the API, as keys of their labels.
const STATUSES = ['queued', 'running', 'completed', 'failed', 'cancelled']
const isActive = (status) => status < 2

const MAX_VARIANTS = 6
const emptyVariant = (n) => ({ name: translate('ai:evals.run.variantName', { number: n }), connectionId: '', model: '', systemPrompt: '', prompt: '{{input}}', maxTokens: 2048 })

const percent = (rate) => formatPercent(rate, 0, '-')
const oneDecimal = (value) => formatNumber(value, { minimumFractionDigits: 1, maximumFractionDigits: 1 }, '-')

// Answers are plain text: a model wrote them, so they are not treated as markup.
function Answer({ result, metrics }) {
  const { t } = useTranslation('ai')

  if (!result) return <span className="mv-table-muted">{t('evals.answer.notYet')}</span>
  if (result.error) return <span className="ai-evals-failed">{result.error}</span>

  return (
    <details className="ai-evals-answer">
      <summary>
        <Icon name={result.passed ? 'check_circle' : 'cancel'} size={16} className={result.passed ? 'ai-evals-passed' : 'ai-evals-failed'} />
        <span>{result.passed ? t('evals.answer.passed') : t('evals.answer.notPassed')}</span>
      </summary>
      <pre>{result.output}</pre>
      <ul>
        {metrics.map((metric, i) => {
          const score = result.scores[i]
          const scoreValues = { metric: METRICS[metric.type]?.label, rating: score?.rating, result: score?.passed ? t('evals.answer.scorePassed') : t('evals.answer.scoreNotPassed') }
          return (
            <li key={i} className={score?.passed ? 'ai-evals-passed' : 'ai-evals-failed'}>
              {score?.rating ? t('evals.answer.scoreRated', scoreValues) : t('evals.answer.score', scoreValues)}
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
  const { t } = useTranslation('ai')

  const rows = [
    { label: t('evals.compare.passed'), value: v => t('evals.ofTotal', { value: formatNumber(v.passed), total: formatNumber(run.cases.length) }) },
    ...run.metrics.flatMap((metric, i) => [
      { label: METRICS[metric.type]?.label, value: v => percent(v.metricPassRates[i]) },
      ...(metric.type === JUDGE ? [{ label: t('evals.compare.averageRating'), value: v => oneDecimal(v.averageRatings[i]) }] : [])
    ]),
    { label: t('evals.compare.failedCalls'), value: v => formatNumber(v.errors) },
    { label: t('evals.compare.costWithoutJudges'), value: v => (v.unknownCostCalls > 0 && v.cost !== null ? t('evals.compare.costUnknown', { cost: formatCost(v.cost), unknown: formatNumber(v.unknownCostCalls) }) : formatCost(v.cost)) },
    { label: t('evals.compare.averageDuration'), value: v => (v.averageDurationMs === null ? '-' : t('evals.compare.seconds', { value: oneDecimal(v.averageDurationMs / 1000) })) }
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
                  <th key={i}>{v.variant.name}<span className="mv-table-muted">{v.connectionName || t('evals.dataset.deletedConnection')}{v.variant.model ? ` · ${v.variant.model}` : ''}</span></th>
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

      <h2>{t('evals.dataset.answers')}</h2>
      <div className="mv-table-card">
        <div className="mv-table-scroll">
          <table className="mv-table ai-evals-compare">
            <thead>
              <tr>
                <th>{t('evals.dataset.case')}</th>
                {run.variants.map((v, i) => <th key={i}>{v.variant.name}</th>)}
              </tr>
            </thead>
            <tbody>
              {run.cases.map((item, c) => (
                <tr key={c}>
                  <td>
                    <span className="mv-table-primary">{item.name || t('evals.form.caseNumber', { number: c + 1 })}</span>
                    <span className="mv-table-muted ai-evals-input">{item.input}</span>
                  </td>
                  {run.variants.map((_, i) => <td key={i}><Answer result={run.results.find(r => r.caseIndex === c && r.variantIndex === i)} metrics={run.metrics} /></td>)}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </div>

      <h2>{t('evals.dataset.prompts')}</h2>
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
  const { t } = useTranslation('ai')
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
      setError(getApiErrorMessage(err, t('evals.runErrors.load')))
    } finally {
      setLoading(false)
    }
  }, [id, runId, t])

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
    setForm({ name: t('evals.run.defaultName', { number: runs.length + 1 }), variants: run ? run.variants.map(v => ({ ...v.variant, model: v.variant.model || '', systemPrompt: v.variant.systemPrompt || '' })) : [emptyVariant(1), emptyVariant(2)] })
    setFormError('')
    setShowForm(true)
    aiConnectionService.getAll()
      .then(response => {
        const list = response?.data?.data || response?.data || []
        const fallback = list.find(c => c.isDefault)?.id

        setConnections(list)

        // The project's default connection, for the variants nobody chose one for yet.
        if (fallback) setForm(prev => ({ ...prev, variants: prev.variants.map(v => (v.connectionId ? v : { ...v, connectionId: fallback })) }))
      })
      .catch(() => setConnections([]))
  }

  const setVariant = (index, field, value) => setForm(prev => ({ ...prev, variants: prev.variants.map((v, i) => (i === index ? { ...v, [field]: value } : v)) }))

  const handleStart = async () => {
    if (form.variants.some(v => !v.connectionId)) {
      setFormError(t('evals.run.chooseConnection'))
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
        setFormError(response.messages?.map(m => m.message).join(' ') || t('evals.run.startFailed'))
        return
      }

      reportToTour('eval run started')
      setShowForm(false)
      setSearchParams({ run: response.data })
      load()
    } catch (err) {
      setFormError(getApiErrorMessage(err, t('evals.run.startFailed')))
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
    const confirmed = await showConfirm(t('evals.deleteRun.message', { name: item.name }), t('evals.deleteRun.title'), t('common:actions.delete'), t('common:actions.cancel'))
    if (!confirmed) return

    if (item.id === runId) setSearchParams({})
    await change(() => aiEvalService.deleteRun(item.id), t('evals.runErrors.delete'))
  }

  if (loading) return <SkeletonTable rows={6} columns={5} />
  if (error) return <div className="error">{error}</div>

  const activeRun = runs.some(item => isActive(item.status))
  const lastRunAt = runs.reduce((latest, item) => (!latest || new Date(item.createdAt) > new Date(latest) ? item.createdAt : latest), null)
  const calls = (dataset?.cases.length || 0) * form.variants.length * (1 + (dataset?.metrics.filter(m => m.type === JUDGE).length || 0))

  return (
    <div className="page role-list ai-evals">
      <Modal {...modalProps} />

      <DetailHeader
        backTo="/ai-evals"
        backLabel={t('evals.dataset.back')}
        icon="science"
        tone={activeRun ? 'run' : 'accent'}
        title={dataset?.name || t('evals.dataset.fallbackName')}
        badges={activeRun && <DetailBadge tone="run" dot>{t('evals.status.running')}</DetailBadge>}
        description={dataset?.description || null}
        actions={
          <button type="button" className="dtl-btn dtl-btn--primary" data-tour="ai-evals.new-run" onClick={openForm} disabled={!dataset}>
            <Icon name="play_arrow" size={18} />
            <span>{t('evals.dataset.newRun')}</span>
          </button>
        }
        facts={dataset ? [
          { key: 'cases', icon: 'list_alt', label: t('evals.columns.cases'), value: formatNumber(dataset.cases.length) },
          {
            key: 'metrics',
            icon: 'rule',
            label: t('evals.columns.metrics'),
            value: formatNumber(dataset.metrics.length),
          },
          { key: 'lastRun', icon: 'history', label: t('evals.columns.lastRun'), value: lastRunAt ? formatDateTimeIntl(lastRunAt) : t('common:state.never') },
        ] : null}
      />

      <div className="mv-table-card">
        <div className="mv-table-scroll">
          <table className="mv-table">
            <thead>
              <tr>
                <th>{t('evals.dataset.columns.run')}</th>
                <th>{t('common:fields.status')}</th>
                <th>{t('evals.dataset.columns.answers')}</th>
                <th>{t('common:fields.startedAt')}</th>
                <th className="mv-table-actions">{t('common:fields.actions')}</th>
              </tr>
            </thead>
            <tbody>
              {runs.length === 0 && <tr><td colSpan={5}>{t('evals.dataset.noRuns')}</td></tr>}
              {runs.map(item => (
                <tr key={item.id} className={`mv-table-row is-clickable${item.id === runId ? ' ai-evals-selected' : ''}`} onClick={() => setSearchParams({ run: item.id })}>
                  <td><span className="mv-table-primary">{item.name}</span><span className="mv-table-muted">{item.createdBy}</span></td>
                  <td>{STATUSES[item.status] ? t(`evals.status.${STATUSES[item.status]}`) : item.status}</td>
                  <td className="ai-evals-number">{t('evals.ofTotal', { value: formatNumber(item.done), total: formatNumber(item.total) })}</td>
                  <td>{formatDateTimeIntl(item.createdAt)}</td>
                  <td className="mv-table-actions">
                    <TableActions>
                      {isActive(item.status) && <ActionButton intent="danger" icon="stop" title={t('common:actions.cancel')} onClick={() => change(() => aiEvalService.cancelRun(item.id), t('evals.runErrors.cancel'))} />}
                      <ActionButton intent="danger" icon="delete" title={t('common:actions.delete')} onClick={() => handleDelete(item)} />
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
          <div className="form-modal" role="dialog" aria-modal="true" aria-label={t('evals.dataset.newRun')}>
            <div className="form-modal-header">
              <h2>{t('evals.dataset.newRun')}</h2>
              <button className="modal-close-btn" onClick={() => setShowForm(false)} aria-label={t('common:actions.close')}><Icon name="close" size={20} /></button>
            </div>

            <div className="form-modal-body" data-tour-scope="ai-evals.run.form">
              {formError && <div className="form-error" role="alert"><Icon name="error" size={16} /><span>{formError}</span></div>}

              <div className="form-group">
                <label htmlFor="runName">{t('common:fields.name')} *</label>
                <input id="runName" className="form-input" value={form.name} onChange={(e) => setForm(prev => ({ ...prev, name: e.target.value }))} />
              </div>

              {form.variants.map((variant, i) => (
                <div className="ai-evals-item" key={i}>
                  <div className="ai-evals-item-head">
                    <input className="form-input" aria-label={t('evals.run.variantNameLabel', { number: i + 1 })} value={variant.name} onChange={(e) => setVariant(i, 'name', e.target.value)} />
                    <ActionButton intent="danger" icon="delete" title={t('evals.run.removeVariant', { number: i + 1 })} onClick={() => setForm(prev => ({ ...prev, variants: prev.variants.filter((_, n) => n !== i) }))} />
                  </div>
                  <div className="ai-evals-pair">
                    <label>{t('evals.form.aiConnection')} *
                      <Select className="form-input" value={variant.connectionId} onChange={(e) => setVariant(i, 'connectionId', e.target.value)}>
                        <option value="">{t('evals.form.choose')}</option>
                        {connections.map(c => <option key={c.id} value={c.id}>{c.name}</option>)}
                      </Select>
                    </label>
                    <label>{t('evals.form.model')}<input className="form-input" placeholder={t('evals.form.modelPlaceholder')} value={variant.model} onChange={(e) => setVariant(i, 'model', e.target.value)} /></label>
                    <label>{t('evals.run.outputTokens')}<input type="number" min="1" className="form-input" value={variant.maxTokens} onChange={(e) => setVariant(i, 'maxTokens', e.target.value)} /></label>
                  </div>
                  <label>{t('evals.run.systemPrompt')}<textarea className="form-input" rows={2} value={variant.systemPrompt} onChange={(e) => setVariant(i, 'systemPrompt', e.target.value)} /></label>
                  <label>{t('evals.run.prompt', { token: '{{input}}' })}<textarea className="form-input" rows={4} value={variant.prompt} onChange={(e) => setVariant(i, 'prompt', e.target.value)} /></label>
                </div>
              ))}
              {form.variants.length < MAX_VARIANTS && <button className="btn-cancel" data-tour="ai-evals.add-variant" onClick={() => setForm(prev => ({ ...prev, variants: [...prev.variants, { ...emptyVariant(prev.variants.length + 1), connectionId: connections.find(c => c.isDefault)?.id ?? '' }] }))}>{t('evals.run.addVariant')}</button>}
            </div>

            <div className="form-modal-footer">
              <span className="field-hint">{t('evals.run.calls', { count: calls })}</span>
              <button className="btn-cancel" onClick={() => setShowForm(false)}>{t('common:actions.cancel')}</button>
              <button className="btn-submit" data-tour="ai-evals.start-run" onClick={handleStart} disabled={starting}>{starting ? t('evals.run.starting') : t('evals.run.start')}</button>
            </div>
          </div>
        </div>
      )}
    </div>
  )
}

export default AiEvalDataset
