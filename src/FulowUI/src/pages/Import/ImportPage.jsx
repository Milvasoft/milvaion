import { useCallback, useEffect, useMemo, useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'
import Select from '../../components/Select'
import importService from '../../services/importService'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { userCan } from '../../utils/permissions'
import { formatDate } from '../../utils/dateUtils'
import { PageHeader } from '../Settings/SettingsHubParts'
import {
  IMPORT_SOURCES,
  WIZARD_STEPS,
  actionLabel,
  canContinue,
  defaultSelection,
  entityPath,
  filesProblem,
  findSource,
  groupByStatus,
  importRequest,
  initialWizardState,
  pastedFile,
  reportSummary,
  resultLabel,
  selectAll,
  selectedKeys,
  selectionSummary,
  stepIndex,
  statusLabel,
  statusTone,
  stepsToFinish,
  toggleItem,
  withFile,
  zipBlob,
} from './importWizard'
import { webhookUrl } from '../Workflows/webhookTrigger'
import useDataChanged from '../../hooks/useDataChanged'
import './ImportPage.css'

const PORTED = ['Hangfire', 'Quartz', 'Temporal']

/**
 * Imports jobs and workflows from other schedulers: choose the source, upload or paste its export,
 * read the plan, choose the items, apply, and read the report. Also the settings section "Import".
 */
function ImportPage() {
  const { t } = useTranslation('import')
  const [params] = useSearchParams()
  const [state, setState] = useState(() => initialWizardState(params.get('source')))
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [paste, setPaste] = useState('')
  const [expanded, setExpanded] = useState(() => new Set())
  const [history, setHistory] = useState(null)

  const canPlan = userCan('ImportManagement.Plan')
  const canApply = userCan('ImportManagement.Apply')
  const canList = userCan('ImportManagement.List')
  const source = findSource(state.source)

  const update = useCallback((changes) => setState(current => ({ ...current, ...changes })), [])

  const loadHistory = useCallback(async () => {
    if (!canList) return

    try {
      const response = await importService.items()
      setHistory(response?.data ?? [])
    } catch {
      setHistory([])
    }
  }, [canList])

  useDataChanged(() => loadHistory())

  useEffect(() => { loadHistory() }, [loadHistory])

  const goTo = (step) => {
    setError('')
    update({ step })
  }

  const runPlan = async () => {
    setBusy(true)
    setError('')

    try {
      const response = await importService.plan(importRequest(state))
      const plan = response?.data

      update({ plan, selection: defaultSelection(plan), step: 'plan', report: null })
      setExpanded(new Set(plan.items.filter(item => item.status === 'NeedsAttention').slice(0, 3).map(item => item.key)))
    } catch (err) {
      setError(getApiErrorMessage(err, t('errors.read')))
    } finally {
      setBusy(false)
    }
  }

  const runApply = async () => {
    setBusy(true)
    setError('')

    try {
      const response = await importService.apply(importRequest(state, selectedKeys(state.plan, state.selection)))

      reportToTour('import applied')
      update({ report: response?.data, step: 'report' })
      loadHistory()
    } catch (err) {
      setError(getApiErrorMessage(err, t('errors.apply')))
    } finally {
      setBusy(false)
    }
  }

  const downloadFiles = async () => {
    setBusy(true)
    setError('')

    try {
      const response = await importService.files(importRequest(state))
      const url = URL.createObjectURL(zipBlob(response.data.content))
      const link = document.createElement('a')

      link.href = url
      link.download = response.data.fileName
      link.click()
      setTimeout(() => URL.revokeObjectURL(url), 1000)
    } catch (err) {
      setError(getApiErrorMessage(err, t('errors.files')))
    } finally {
      setBusy(false)
    }
  }

  const readFiles = async (fileList) => {
    let files = state.files

    for (const file of Array.from(fileList ?? [])) {
      files = withFile(files, { name: file.name, content: await file.text() })
    }

    update({ files })
  }

  const next = () => {
    if (state.step === 'files') return runPlan()
    if (state.step === 'select') return runApply()

    goTo(WIZARD_STEPS[stepIndex(state.step) + 1].id)
  }

  const back = () => goTo(WIZARD_STEPS[Math.max(0, stepIndex(state.step) - 1)].id)

  const restart = () => {
    setState(initialWizardState(state.source))
    setPaste('')
    setError('')
  }

  if (!canPlan) {
    return (
      <div className="page import-page">
        <PageHeader icon="upload_file" title={t('title')} />
        <div className="import-card import-empty">{t('permission.plan')}</div>
      </div>
    )
  }

  const problem = state.step === 'files' ? filesProblem(state.files) : null

  return (
    <div className="page import-page">
      <PageHeader icon="upload_file" title={t('title')} />

      <ol className="import-steps" aria-label={t('steps.aria')}>
        {WIZARD_STEPS.map((step, index) => (
          <li key={step.id} className={index < stepIndex(state.step) ? 'is-done' : index === stepIndex(state.step) ? 'is-current' : ''} aria-current={step.id === state.step ? 'step' : undefined}>
            <span className="import-step-number">{index < stepIndex(state.step) ? <Icon name="check" size={14} /> : index + 1}</span>
            <span>{step.label}</span>
          </li>
        ))}
      </ol>

      {error && <div className="import-error" role="alert"><Icon name="error" size={18} />{error}</div>}

      <div className="import-card" data-tour-scope="import.form">
        {state.step === 'source' && <SourceStep state={state} update={update} />}
        {state.step === 'files' && <FilesStep state={state} update={update} source={source} paste={paste} setPaste={setPaste} readFiles={readFiles} problem={problem} />}
        {state.step === 'plan' && <PlanStep plan={state.plan} expanded={expanded} setExpanded={setExpanded} downloadFiles={downloadFiles} busy={busy} />}
        {state.step === 'select' && <SelectStep plan={state.plan} selection={state.selection} setSelection={(selection) => update({ selection })} canApply={canApply} />}
        {state.step === 'report' && <ReportStep report={state.report} source={source} />}

        <div className="import-footer">
          {state.step !== 'source' && state.step !== 'report' && (
            <button type="button" className="import-btn is-secondary" onClick={back} disabled={busy}>
              <Icon name="arrow_back" size={18} />{t('nav.back')}
            </button>
          )}
          <span className="import-footer-spacer" />
          {state.step === 'report' ? (
            <button type="button" className="import-btn" data-tour="import.restart" onClick={restart}><Icon name="restart_alt" size={18} />{t('nav.importMore')}</button>
          ) : (
            <button type="button" className="import-btn" data-tour="import.next" onClick={next} disabled={busy || !canContinue(state) || (state.step === 'select' && !canApply)}>
              {busy && <span className="import-spinner" aria-hidden="true" />}
              {state.step === 'files' ? t('nav.readFiles') : state.step === 'select' ? t('nav.apply') : t('nav.continue')}
              {!busy && <Icon name={state.step === 'select' ? 'done_all' : 'arrow_forward'} size={18} />}
            </button>
          )}
        </div>
      </div>

      {canList && history && history.length > 0 && <History items={history} />}
    </div>
  )
}

function SourceStep({ state, update }) {
  const { t } = useTranslation('import')
  const ported = PORTED.includes(state.source)

  return (
    <>
      <h3 className="import-title">{t('source.question')}</h3>
      <div className="import-sources" role="radiogroup" aria-label={t('source.aria')}>
        {IMPORT_SOURCES.map(source => (
          <button
            key={source.id}
            type="button"
            role="radio"
            aria-checked={state.source === source.id}
            className={'import-source' + (state.source === source.id ? ' is-selected' : '')}
            onClick={() => update({ source: source.id, files: state.source === source.id ? state.files : [], plan: null })}
          >
            <Icon name={source.icon} size={26} />
            <span className="import-source-name">{source.label}</span>
            <span className="import-source-what">{source.what}</span>
          </button>
        ))}
      </div>

      {state.source && (
        <details className="import-options">
          <summary>{t('source.options')}</summary>
          <div className="import-options-grid">
            <Option label={t('source.httpWorker')} value={state.options.httpWorkerId} placeholder={t('source.registered')} onChange={(v) => update({ options: { ...state.options, httpWorkerId: v } })} />
            <Option label={t('source.commandWorker')} value={state.options.commandWorkerId} placeholder={t('source.registered')} onChange={(v) => update({ options: { ...state.options, commandWorkerId: v } })} />
            {state.source === 'Kestra' && <Option label={t('source.sqlWorker')} value={state.options.sqlWorkerId} placeholder={t('source.registered')} onChange={(v) => update({ options: { ...state.options, sqlWorkerId: v } })} />}
            {ported && <Option label={t('source.targetWorker')} value={state.options.targetWorkerId} placeholder={`${state.source.toLowerCase()}-worker`} onChange={(v) => update({ options: { ...state.options, targetWorkerId: v } })} />}
            <Option label={t('source.timeZone')} value={state.options.timeZoneId} placeholder="UTC" onChange={(v) => update({ options: { ...state.options, timeZoneId: v } })} />
            {state.source === 'Crontab' && (
              <label className="import-option">
                <span>{t('source.crontabFormat')}</span>
                <Select className="form-input" value={state.options.crontabFormat ?? ''} onChange={(e) => update({ options: { ...state.options, crontabFormat: e.target.value } })}>
                  <option value="">{t('source.detect')}</option>
                  <option value="user">{t('source.userCrontab')}</option>
                  <option value="system">{t('source.systemCrontab')}</option>
                </Select>
              </label>
            )}
          </div>
        </details>
      )}
    </>
  )
}

SourceStep.propTypes = { state: PropTypes.object.isRequired, update: PropTypes.func.isRequired }

function Option({ label, value, placeholder, onChange }) {
  return (
    <label className="import-option">
      <span>{label}</span>
      <input className="form-input" value={value ?? ''} placeholder={placeholder} onChange={(e) => onChange(e.target.value)} />
    </label>
  )
}

Option.propTypes = { label: PropTypes.string.isRequired, value: PropTypes.string, placeholder: PropTypes.string, onChange: PropTypes.func.isRequired }

function FilesStep({ state, update, source, paste, setPaste, readFiles, problem }) {
  const { t } = useTranslation('import')
  const [dragging, setDragging] = useState(false)

  return (
    <>
      <h3 className="import-title">{t('files.title', { source: source?.label })}</h3>
      <p className="import-hint">{source?.hint} {t('files.safety')}</p>

      <label
        data-tour="import.upload"
        className={'import-drop' + (dragging ? ' is-dragging' : '')}
        onDragOver={(e) => { e.preventDefault(); setDragging(true) }}
        onDragLeave={() => setDragging(false)}
        onDrop={(e) => { e.preventDefault(); setDragging(false); readFiles(e.dataTransfer.files) }}
      >
        <Icon name="upload_file" size={30} />
        <span>{t('files.drop')} <strong>{t('files.choose')}</strong></span>
        <input type="file" multiple accept={source?.accept === '.txt,.cron,*' ? undefined : source?.accept} onChange={(e) => { readFiles(e.target.files); e.target.value = '' }} />
      </label>

      <div className="import-paste">
        <textarea className="form-input" rows={6} value={paste} onChange={(e) => setPaste(e.target.value)} placeholder={t('files.paste')} spellCheck={false} aria-label={t('files.pasteAria')} />
        <button type="button" className="import-btn is-secondary" data-tour="import.add-paste" disabled={!paste.trim()} onClick={() => { update({ files: withFile(state.files, pastedFile(paste, state.source)) }); setPaste('') }}>
          <Icon name="add" size={18} />{t('files.addPaste')}
        </button>
      </div>

      {state.files.length > 0 && (
        <ul className="import-files">
          {state.files.map(file => (
            <li key={file.name}>
              <Icon name="description" size={18} />
              <span className="import-file-name">{file.name}</span>
              <span className="import-muted">{t('files.size', { size: (new TextEncoder().encode(file.content).length / 1024).toFixed(1) })}</span>
              <button type="button" className="import-icon-btn" aria-label={t('files.remove', { name: file.name })} onClick={() => update({ files: state.files.filter(f => f.name !== file.name) })}>
                <Icon name="close" size={16} />
              </button>
            </li>
          ))}
        </ul>
      )}

      {problem && <div className="import-error" role="alert">{problem}</div>}
    </>
  )
}

FilesStep.propTypes = {
  state: PropTypes.object.isRequired,
  update: PropTypes.func.isRequired,
  source: PropTypes.object,
  paste: PropTypes.string.isRequired,
  setPaste: PropTypes.func.isRequired,
  readFiles: PropTypes.func.isRequired,
  problem: PropTypes.string,
}

function StatusBadge({ status }) {
  return <span className={`import-badge is-${statusTone(status)}`}>{statusLabel(status)}</span>
}

StatusBadge.propTypes = { status: PropTypes.string.isRequired }

function Notes({ notes }) {
  if (!notes?.length) return null

  return (
    <ul className="import-notes">
      {notes.map((note, index) => (
        <li key={index} className={`is-${note.level.toLowerCase()}`}>
          <Icon name={note.level === 'Info' ? 'info' : note.level === 'Attention' ? 'build' : 'block'} size={16} />
          <span>{note.message}</span>
        </li>
      ))}
    </ul>
  )
}

Notes.propTypes = { notes: PropTypes.array }

function PlanStep({ plan, expanded, setExpanded, downloadFiles, busy }) {
  const { t } = useTranslation('import')
  const groups = useMemo(() => groupByStatus(plan?.items), [plan])

  if (!plan) return null

  const toggle = (key) => setExpanded(current => {
    const next = new Set(current)

    if (next.has(key)) next.delete(key)
    else next.add(key)

    return next
  })

  return (
    <>
      <div className="import-summary">
        <div className="import-stat is-ok"><strong>{plan.summary.converted}</strong><span>{t('plan.converted')}</span></div>
        <div className="import-stat is-warn"><strong>{plan.summary.needsAttention}</strong><span>{t('plan.needAttention')}</span></div>
        <div className="import-stat is-bad"><strong>{plan.summary.unsupported}</strong><span>{t('plan.unsupported')}</span></div>
        {(plan.summary.updates > 0 || plan.summary.unchanged > 0) && (
          <div className="import-stat"><strong>{plan.summary.updates}/{plan.summary.unchanged}</strong><span>{t('plan.updatesUnchanged')}</span></div>
        )}
      </div>

      <Notes notes={plan.notes} />

      {plan.secrets.length > 0 && (
        <section className="import-section">
          <h4><Icon name="key" size={18} />{t('plan.secretsTitle')}</h4>
          <p className="import-hint">{t('plan.secretsHint')}</p>
          <table className="import-table">
            <thead><tr><th>{t('plan.secretName')}</th><th>{t('plan.foundIn')}</th><th>{t('plan.inProject')}</th></tr></thead>
            <tbody>
              {plan.secrets.map(secret => (
                <tr key={secret.name}>
                  <td><code>{secret.name}</code></td>
                  <td className="import-muted">{secret.foundIn}</td>
                  <td>{secret.exists ? <span className="import-badge is-ok">{t('plan.exists')}</span> : <Link to="/settings/secrets">{t('plan.create')}</Link>}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </section>
      )}

      {plan.files.length > 0 && (
        <section className="import-section">
          <h4><Icon name="folder_zip" size={18} />{t('plan.filesTitle')}</h4>
          <ul className="import-generated">
            {plan.files.map(file => <li key={file.path}><code>{file.path}</code><span className="import-muted">{file.description}</span></li>)}
          </ul>
          <button type="button" className="import-btn is-secondary" data-tour="import.download" onClick={downloadFiles} disabled={busy}><Icon name="download" size={18} />{t('plan.download')}</button>
        </section>
      )}

      {['NeedsAttention', 'Converted', 'Unsupported'].filter(status => groups[status].length > 0).map(status => (
        <section key={status} className="import-section">
          <h4><StatusBadge status={status} /><span className="import-muted">{groups[status].length}</span></h4>
          <ul className="import-items">
            {groups[status].map(item => (
              <li key={item.key} className={expanded.has(item.key) ? 'is-open' : ''}>
                <button type="button" className="import-item-head" onClick={() => toggle(item.key)} aria-expanded={expanded.has(item.key)}>
                  <Icon name={item.kind === 'Workflow' ? 'account_tree' : 'work'} size={18} />
                  <span className="import-item-name">{item.name}</span>
                  <span className="import-muted import-item-summary">{item.summary}</span>
                  {item.action !== 'None' && <span className="import-action">{actionLabel(item.action)}</span>}
                  <Icon name={expanded.has(item.key) ? 'expand_less' : 'expand_more'} size={18} />
                </button>
                {expanded.has(item.key) && <ItemDetail item={item} />}
              </li>
            ))}
          </ul>
        </section>
      ))}
    </>
  )
}

PlanStep.propTypes = { plan: PropTypes.object, expanded: PropTypes.instanceOf(Set).isRequired, setExpanded: PropTypes.func.isRequired, downloadFiles: PropTypes.func.isRequired, busy: PropTypes.bool }

function ItemDetail({ item }) {
  const { t } = useTranslation('import')
  const steps = stepsToFinish(item)

  return (
    <div className="import-item-body">
      <Notes notes={item.notes} />

      {item.job && (
        <dl className="import-facts">
          <dt>{t('item.worker')}</dt><dd><code>{item.job.workerId}</code> · {item.job.jobName}</dd>
          {item.job.cron && <><dt>{t('item.schedule')}</dt><dd><code>{item.job.cron}</code> {item.job.timeZoneId}</dd></>}
          <dt>{t('item.after')}</dt><dd>{item.job.isActive ? t('item.on') : t('item.off')}</dd>
        </dl>
      )}

      {item.workflow && (
        <>
          <dl className="import-facts">
            <dt>{t('item.steps')}</dt><dd>{item.workflow.children?.length ? t('item.loops', { steps: item.workflow.steps.length, count: item.workflow.children.length }) : item.workflow.steps.length}</dd>
            {item.workflow.cron && <><dt>{t('item.schedule')}</dt><dd><code>{item.workflow.cron}</code> {item.workflow.timeZoneId}</dd></>}
            {item.workflow.triggers?.length > 0 && <><dt>{t('item.webhooks')}</dt><dd>{item.workflow.triggers.map(t => t.name).join(', ')}</dd></>}
            <dt>{t('item.after')}</dt><dd>{item.workflow.isActive ? t('item.on') : t('item.off')}</dd>
          </dl>

          {steps.length > 0 && (
            <ul className="import-steps-todo">
              {steps.map(({ workflow, step }) => (
                <li key={`${workflow}/${step.key}`}>
                  <strong>{step.name}</strong> <span className="import-muted">({step.sourceType})</span>
                  <Notes notes={step.notes.filter(note => note.level !== 'Info')} />
                </li>
              ))}
            </ul>
          )}
        </>
      )}
    </div>
  )
}

ItemDetail.propTypes = { item: PropTypes.object.isRequired }

function SelectStep({ plan, selection, setSelection, canApply }) {
  const { t } = useTranslation('import')
  const summary = selectionSummary(plan, selection)
  const importable = plan.items.filter(item => item.status !== 'Unsupported')

  return (
    <>
      <div className="import-select-head">
        <h3 className="import-title">{t('select.title')}</h3>
        <div className="import-select-all">
          <button type="button" className="import-link" onClick={() => setSelection(selectAll(plan, true))}>{t('select.all')}</button>
          <button type="button" className="import-link" onClick={() => setSelection(selectAll(plan, false))}>{t('select.none')}</button>
        </div>
      </div>

      <ul className="import-choices">
        {importable.map(item => (
          <li key={item.key}>
            <label>
              <input type="checkbox" checked={selection.has(item.key)} onChange={() => setSelection(toggleItem(plan, selection, item.key))} />
              <Icon name={item.kind === 'Workflow' ? 'account_tree' : 'work'} size={18} />
              <span className="import-item-name">{item.name}</span>
              <StatusBadge status={item.status} />
              <span className="import-action">{actionLabel(item.action)}</span>
            </label>
            {item.dependsOn?.length > 0 && <span className="import-muted import-depends">{t('select.alsoCreates', { names: item.dependsOn.map(key => plan.items.find(i => i.key === key)?.name ?? key).join(', ') })}</span>}
          </li>
        ))}
      </ul>

      <p className="import-hint">
        {t('select.summary', { total: summary.total, create: summary.create, update: summary.update, unchanged: summary.unchanged })}
        {summary.disabled > 0 && ` ${t('select.disabled', { count: summary.disabled })}`}
        {summary.missingSecrets.length > 0 && ` ${t('select.secrets', { names: summary.missingSecrets.join(', ') })}`}
      </p>

      {!canApply && <div className="import-error" role="alert">{t('permission.apply')}</div>}
    </>
  )
}

SelectStep.propTypes = { plan: PropTypes.object.isRequired, selection: PropTypes.instanceOf(Set).isRequired, setSelection: PropTypes.func.isRequired, canApply: PropTypes.bool }

function ReportStep({ report, source }) {
  const { t } = useTranslation('import')
  const [copied, setCopied] = useState(null)

  if (!report) return null

  const summary = reportSummary(report)

  const copy = async (text) => {
    try {
      await navigator.clipboard.writeText(text)
      setCopied(text)
    } catch {
      setCopied(null)
    }
  }

  return (
    <>
      <h3 className="import-title">{t('report.title', { source: source?.label })}</h3>
      <div className="import-summary">
        <div className="import-stat is-ok"><strong>{summary.created}</strong><span>{t('report.created')}</span></div>
        <div className="import-stat"><strong>{summary.updated}</strong><span>{t('report.updated')}</span></div>
        <div className="import-stat"><strong>{summary.unchanged + summary.leftAlone}</strong><span>{t('report.unchanged')}</span></div>
        <div className="import-stat is-warn"><strong>{summary.disabled}</strong><span>{t('report.off')}</span></div>
      </div>

      {report.triggerTokens.length > 0 && (
        <section className="import-section import-tokens">
          <h4><Icon name="webhook" size={18} />{t('report.tokensTitle')}</h4>
          <p className="import-hint">{t('report.tokensHint')}</p>
          <ul>
            {report.triggerTokens.map(token => (
              <li key={token.path}>
                <span>{token.workflow} · {token.trigger}</span>
                <code>{webhookUrl(token.path)}</code>
                <button type="button" className="import-icon-btn" aria-label={t('report.copy')} onClick={() => copy(webhookUrl(token.path))}>
                  <Icon name={copied === webhookUrl(token.path) ? 'check' : 'content_copy'} size={16} />
                </button>
              </li>
            ))}
          </ul>
        </section>
      )}

      {report.secrets.some(secret => !secret.exists) && (
        <section className="import-section">
          <h4><Icon name="key" size={18} />{t('report.secretsTitle')}</h4>
          <p className="import-hint">{report.secrets.filter(secret => !secret.exists).map(secret => secret.name).join(', ')}. <Link to="/settings/secrets">{t('report.openSecrets')}</Link></p>
        </section>
      )}

      <table className="import-table">
        <thead><tr><th>{t('report.item')}</th><th>{t('report.result')}</th><th>{t('report.state')}</th><th>{t('report.toFinish')}</th></tr></thead>
        <tbody>
          {report.items.map(row => (
            <tr key={row.key}>
              <td>{entityPath(row) ? <Link to={entityPath(row)}>{row.name}</Link> : row.name}</td>
              <td>{resultLabel(row.result)}</td>
              <td>{row.entityId ? (row.isActive ? <span className="import-badge is-ok">{t('item.on')}</span> : <span className="import-badge is-warn">{t('item.off')}</span>) : <StatusBadge status={row.status} />}</td>
              <td className="import-muted">{row.notes.map(note => note.message).join(' ')}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </>
  )
}

ReportStep.propTypes = { report: PropTypes.object, source: PropTypes.object }

function History({ items }) {
  const { t } = useTranslation('import')
  return (
    <div className="import-card import-history">
      <h3 className="import-title">{t('history.title')}</h3>
      <table className="import-table">
        <thead><tr><th>{t('history.name')}</th><th>{t('history.source')}</th><th>{t('history.originalId')}</th><th>{t('history.status')}</th><th>{t('history.imported')}</th></tr></thead>
        <tbody>
          {items.filter(item => item.kind !== 'StepJob').slice(0, 50).map(item => (
            <tr key={`${item.source}/${item.kind}/${item.originalId}`}>
              <td>{entityPath(item) ? <Link to={entityPath(item)}>{item.name}</Link> : item.name}</td>
              <td>{IMPORT_SOURCES.find(s => s.id.toLowerCase() === item.source)?.label ?? item.source}</td>
              <td><code>{item.originalId}</code></td>
              <td><StatusBadge status={item.status} /></td>
              <td className="import-muted">{formatDate(item.importedAt)}{item.importedBy ? ` · ${item.importedBy}` : ''}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

History.propTypes = { items: PropTypes.array.isRequired }

export default ImportPage
