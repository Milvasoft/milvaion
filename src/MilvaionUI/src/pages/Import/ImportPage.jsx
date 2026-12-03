import { useCallback, useEffect, useMemo, useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import PropTypes from 'prop-types'
import Icon from '../../components/Icon'
import Select from '../../components/Select'
import importService from '../../services/importService'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { userCan } from '../../utils/permissions'
import { formatDate } from '../../utils/dateUtils'
import { PageHeader } from '../Settings/SettingsHubParts'
import {
  ACTION_LABELS,
  IMPORT_SOURCES,
  STATUS_LABELS,
  WIZARD_STEPS,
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
  selectAll,
  selectedKeys,
  selectionSummary,
  stepIndex,
  statusTone,
  stepsToFinish,
  toggleItem,
  withFile,
  zipBlob,
} from './importWizard'
import './ImportPage.css'

const PORTED = ['Hangfire', 'Quartz', 'Temporal']

/**
 * Imports jobs and workflows from other schedulers: choose the source, upload or paste its export,
 * read the plan, choose the items, apply, and read the report. Also the settings section "Import".
 */
function ImportPage() {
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
      setError(getApiErrorMessage(err, 'The files could not be read.'))
    } finally {
      setBusy(false)
    }
  }

  const runApply = async () => {
    setBusy(true)
    setError('')

    try {
      const response = await importService.apply(importRequest(state, selectedKeys(state.plan, state.selection)))

      update({ report: response?.data, step: 'report' })
      loadHistory()
    } catch (err) {
      setError(getApiErrorMessage(err, 'The import could not be applied.'))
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
      setError(getApiErrorMessage(err, 'The files could not be generated.'))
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
        <PageHeader icon="upload_file" title="Import" />
        <div className="import-card import-empty">You need the ImportManagement.Plan permission to import.</div>
      </div>
    )
  }

  const problem = state.step === 'files' ? filesProblem(state.files) : null

  return (
    <div className="page import-page">
      <PageHeader icon="upload_file" title="Import from other schedulers" />

      <ol className="import-steps" aria-label="Import steps">
        {WIZARD_STEPS.map((step, index) => (
          <li key={step.id} className={index < stepIndex(state.step) ? 'is-done' : index === stepIndex(state.step) ? 'is-current' : ''} aria-current={step.id === state.step ? 'step' : undefined}>
            <span className="import-step-number">{index < stepIndex(state.step) ? <Icon name="check" size={14} /> : index + 1}</span>
            <span>{step.label}</span>
          </li>
        ))}
      </ol>

      {error && <div className="import-error" role="alert"><Icon name="error" size={18} />{error}</div>}

      <div className="import-card">
        {state.step === 'source' && <SourceStep state={state} update={update} />}
        {state.step === 'files' && <FilesStep state={state} update={update} source={source} paste={paste} setPaste={setPaste} readFiles={readFiles} problem={problem} />}
        {state.step === 'plan' && <PlanStep plan={state.plan} expanded={expanded} setExpanded={setExpanded} downloadFiles={downloadFiles} busy={busy} />}
        {state.step === 'select' && <SelectStep plan={state.plan} selection={state.selection} setSelection={(selection) => update({ selection })} canApply={canApply} />}
        {state.step === 'report' && <ReportStep report={state.report} source={source} />}

        <div className="import-footer">
          {state.step !== 'source' && state.step !== 'report' && (
            <button type="button" className="import-btn is-secondary" onClick={back} disabled={busy}>
              <Icon name="arrow_back" size={18} />Back
            </button>
          )}
          <span className="import-footer-spacer" />
          {state.step === 'report' ? (
            <button type="button" className="import-btn" onClick={restart}><Icon name="restart_alt" size={18} />Import more</button>
          ) : (
            <button type="button" className="import-btn" onClick={next} disabled={busy || !canContinue(state) || (state.step === 'select' && !canApply)}>
              {busy && <span className="import-spinner" aria-hidden="true" />}
              {state.step === 'files' ? 'Read the files' : state.step === 'select' ? 'Apply' : 'Continue'}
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
  const ported = PORTED.includes(state.source)

  return (
    <>
      <h3 className="import-title">Where do the jobs come from?</h3>
      <div className="import-sources" role="radiogroup" aria-label="Source">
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
          <summary>Workers and time zone</summary>
          <div className="import-options-grid">
            <Option label="HTTP worker" value={state.options.httpWorkerId} placeholder="the registered one" onChange={(v) => update({ options: { ...state.options, httpWorkerId: v } })} />
            <Option label="Command worker" value={state.options.commandWorkerId} placeholder="the registered one" onChange={(v) => update({ options: { ...state.options, commandWorkerId: v } })} />
            {state.source === 'Kestra' && <Option label="SQL worker" value={state.options.sqlWorkerId} placeholder="the registered one" onChange={(v) => update({ options: { ...state.options, sqlWorkerId: v } })} />}
            {ported && <Option label="Worker for the ported jobs" value={state.options.targetWorkerId} placeholder={`${state.source.toLowerCase()}-worker`} onChange={(v) => update({ options: { ...state.options, targetWorkerId: v } })} />}
            <Option label="Time zone of schedules without one" value={state.options.timeZoneId} placeholder="UTC" onChange={(v) => update({ options: { ...state.options, timeZoneId: v } })} />
            {state.source === 'Crontab' && (
              <label className="import-option">
                <span>crontab format</span>
                <Select className="form-input" value={state.options.crontabFormat ?? ''} onChange={(e) => update({ options: { ...state.options, crontabFormat: e.target.value } })}>
                  <option value="">Detect</option>
                  <option value="user">User crontab (crontab -l)</option>
                  <option value="system">System crontab, with a user</option>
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
  const [dragging, setDragging] = useState(false)

  return (
    <>
      <h3 className="import-title">The {source?.label} export</h3>
      <p className="import-hint">{source?.hint} The files are read, never run. Passwords and tokens in them become secret references; their values are not stored.</p>

      <label
        className={'import-drop' + (dragging ? ' is-dragging' : '')}
        onDragOver={(e) => { e.preventDefault(); setDragging(true) }}
        onDragLeave={() => setDragging(false)}
        onDrop={(e) => { e.preventDefault(); setDragging(false); readFiles(e.dataTransfer.files) }}
      >
        <Icon name="upload_file" size={30} />
        <span>Drop files here or <strong>choose files</strong></span>
        <input type="file" multiple accept={source?.accept === '.txt,.cron,*' ? undefined : source?.accept} onChange={(e) => { readFiles(e.target.files); e.target.value = '' }} />
      </label>

      <div className="import-paste">
        <textarea className="form-input" rows={6} value={paste} onChange={(e) => setPaste(e.target.value)} placeholder="…or paste the export here" spellCheck={false} aria-label="Pasted export" />
        <button type="button" className="import-btn is-secondary" disabled={!paste.trim()} onClick={() => { update({ files: withFile(state.files, pastedFile(paste, state.source)) }); setPaste('') }}>
          <Icon name="add" size={18} />Add the pasted text
        </button>
      </div>

      {state.files.length > 0 && (
        <ul className="import-files">
          {state.files.map(file => (
            <li key={file.name}>
              <Icon name="description" size={18} />
              <span className="import-file-name">{file.name}</span>
              <span className="import-muted">{(new TextEncoder().encode(file.content).length / 1024).toFixed(1)} KB</span>
              <button type="button" className="import-icon-btn" aria-label={`Remove ${file.name}`} onClick={() => update({ files: state.files.filter(f => f.name !== file.name) })}>
                <Icon name="close" size={16} />
              </button>
            </li>
          ))}
        </ul>
      )}

      {problem && <div className="import-error">{problem}</div>}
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
  return <span className={`import-badge is-${statusTone(status)}`}>{STATUS_LABELS[status] ?? status}</span>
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
        <div className="import-stat is-ok"><strong>{plan.summary.converted}</strong><span>converted</span></div>
        <div className="import-stat is-warn"><strong>{plan.summary.needsAttention}</strong><span>need attention</span></div>
        <div className="import-stat is-bad"><strong>{plan.summary.unsupported}</strong><span>unsupported</span></div>
        {(plan.summary.updates > 0 || plan.summary.unchanged > 0) && (
          <div className="import-stat"><strong>{plan.summary.updates}/{plan.summary.unchanged}</strong><span>updates / unchanged</span></div>
        )}
      </div>

      <Notes notes={plan.notes} />

      {plan.secrets.length > 0 && (
        <section className="import-section">
          <h4><Icon name="key" size={18} />Secrets to create</h4>
          <p className="import-hint">The credentials in the export became references. Create these secrets in the project; the values are not copied.</p>
          <table className="import-table">
            <thead><tr><th>Name</th><th>Found in</th><th>In the project</th></tr></thead>
            <tbody>
              {plan.secrets.map(secret => (
                <tr key={secret.name}>
                  <td><code>{secret.name}</code></td>
                  <td className="import-muted">{secret.foundIn}</td>
                  <td>{secret.exists ? <span className="import-badge is-ok">Exists</span> : <Link to="/settings/secrets">Create</Link>}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </section>
      )}

      {plan.files.length > 0 && (
        <section className="import-section">
          <h4><Icon name="folder_zip" size={18} />Generated files</h4>
          <ul className="import-generated">
            {plan.files.map(file => <li key={file.path}><code>{file.path}</code><span className="import-muted">{file.description}</span></li>)}
          </ul>
          <button type="button" className="import-btn is-secondary" onClick={downloadFiles} disabled={busy}><Icon name="download" size={18} />Download as zip</button>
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
                  {item.action !== 'None' && <span className="import-action">{ACTION_LABELS[item.action]}</span>}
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
  const steps = stepsToFinish(item)

  return (
    <div className="import-item-body">
      <Notes notes={item.notes} />

      {item.job && (
        <dl className="import-facts">
          <dt>Worker</dt><dd><code>{item.job.workerId}</code> · {item.job.jobName}</dd>
          {item.job.cron && <><dt>Schedule</dt><dd><code>{item.job.cron}</code> {item.job.timeZoneId}</dd></>}
          <dt>After the import</dt><dd>{item.job.isActive ? 'On' : 'Off'}</dd>
        </dl>
      )}

      {item.workflow && (
        <>
          <dl className="import-facts">
            <dt>Steps</dt><dd>{item.workflow.steps.length}{item.workflow.children?.length ? ` + ${item.workflow.children.length} loop workflow(s)` : ''}</dd>
            {item.workflow.cron && <><dt>Schedule</dt><dd><code>{item.workflow.cron}</code> {item.workflow.timeZoneId}</dd></>}
            {item.workflow.triggers?.length > 0 && <><dt>Webhook triggers</dt><dd>{item.workflow.triggers.map(t => t.name).join(', ')}</dd></>}
            <dt>After the import</dt><dd>{item.workflow.isActive ? 'On' : 'Off'}</dd>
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
  const summary = selectionSummary(plan, selection)
  const importable = plan.items.filter(item => item.status !== 'Unsupported')

  return (
    <>
      <div className="import-select-head">
        <h3 className="import-title">Choose what to create</h3>
        <div className="import-select-all">
          <button type="button" className="import-link" onClick={() => setSelection(selectAll(plan, true))}>All</button>
          <button type="button" className="import-link" onClick={() => setSelection(selectAll(plan, false))}>None</button>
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
              <span className="import-action">{ACTION_LABELS[item.action]}</span>
            </label>
            {item.dependsOn?.length > 0 && <span className="import-muted import-depends">Also creates {item.dependsOn.map(key => plan.items.find(i => i.key === key)?.name ?? key).join(', ')}</span>}
          </li>
        ))}
      </ul>

      <p className="import-hint">
        {summary.total} selected: {summary.create} to create, {summary.update} to update{summary.unchanged > 0 ? `, ${summary.unchanged} unchanged` : ''}.
        {summary.disabled > 0 && ` ${summary.disabled} need attention and are created disabled.`}
        {summary.missingSecrets.length > 0 && ` Create the secrets ${summary.missingSecrets.join(', ')} before enabling them.`}
      </p>

      {!canApply && <div className="import-error">You need the ImportManagement.Apply permission to apply an import.</div>}
    </>
  )
}

SelectStep.propTypes = { plan: PropTypes.object.isRequired, selection: PropTypes.instanceOf(Set).isRequired, setSelection: PropTypes.func.isRequired, canApply: PropTypes.bool }

function ReportStep({ report, source }) {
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
      <h3 className="import-title">Imported from {source?.label}</h3>
      <div className="import-summary">
        <div className="import-stat is-ok"><strong>{summary.created}</strong><span>created</span></div>
        <div className="import-stat"><strong>{summary.updated}</strong><span>updated</span></div>
        <div className="import-stat"><strong>{summary.unchanged + summary.leftAlone}</strong><span>unchanged</span></div>
        <div className="import-stat is-warn"><strong>{summary.disabled}</strong><span>created disabled</span></div>
      </div>

      {report.triggerTokens.length > 0 && (
        <section className="import-section import-tokens">
          <h4><Icon name="webhook" size={18} />New webhook addresses</h4>
          <p className="import-hint">Shown once. Point the callers at them; they send POST with a JSON body.</p>
          <ul>
            {report.triggerTokens.map(token => (
              <li key={token.path}>
                <span>{token.workflow} · {token.trigger}</span>
                <code>{window.location.origin}{token.path}</code>
                <button type="button" className="import-icon-btn" aria-label="Copy the address" onClick={() => copy(`${window.location.origin}${token.path}`)}>
                  <Icon name={copied === `${window.location.origin}${token.path}` ? 'check' : 'content_copy'} size={16} />
                </button>
              </li>
            ))}
          </ul>
        </section>
      )}

      {report.secrets.some(secret => !secret.exists) && (
        <section className="import-section">
          <h4><Icon name="key" size={18} />Secrets to create</h4>
          <p className="import-hint">{report.secrets.filter(secret => !secret.exists).map(secret => secret.name).join(', ')}. <Link to="/settings/secrets">Open secrets</Link></p>
        </section>
      )}

      <table className="import-table">
        <thead><tr><th>Item</th><th>Result</th><th>State</th><th>To finish</th></tr></thead>
        <tbody>
          {report.items.map(row => (
            <tr key={row.key}>
              <td>{entityPath(row) ? <Link to={entityPath(row)}>{row.name}</Link> : row.name}</td>
              <td>{row.result}</td>
              <td>{row.entityId ? (row.isActive ? <span className="import-badge is-ok">On</span> : <span className="import-badge is-warn">Off</span>) : <StatusBadge status={row.status} />}</td>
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
  return (
    <div className="import-card import-history">
      <h3 className="import-title">Imported earlier</h3>
      <table className="import-table">
        <thead><tr><th>Name</th><th>Source</th><th>Original id</th><th>Status</th><th>Imported</th></tr></thead>
        <tbody>
          {items.filter(item => item.kind !== 'StepJob').slice(0, 50).map(item => (
            <tr key={`${item.source}/${item.kind}/${item.originalId}`}>
              <td>{entityPath(item) ? <Link to={entityPath(item)}>{item.name}</Link> : item.name}</td>
              <td>{findSource(IMPORT_SOURCES.find(s => s.label.toLowerCase().startsWith(item.source))?.id)?.label ?? item.source}</td>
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
