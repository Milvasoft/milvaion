import { useEffect, useMemo, useState } from 'react'
import PropTypes from 'prop-types'
import Icon from '../../components/Icon'
import Select from '../../components/Select'
import api from '../../services/api'
import projectService, { inProject } from '../../services/projectService'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { FormError, FormModal } from './projectUi'
import { listOf, messageOf } from './projectFormat'

const KIND_LABELS = ['Job', 'Workflow', 'Secret', 'AI connection', 'Connector connection', 'Connector', 'Calendar', 'Notification channel']
const STATUS_LABELS = ['in the target', 'copied', 'missing', 'instance-wide']

const listBody = { pageNumber: 1, rowCount: 1000, sorting: { sortBy: 'Id', type: 1 } }

/**
 * Moving jobs and workflows to another project. The plan comes first: what moves along, what the
 * moved resources need in the target, and what stops the move. Nothing changes until it is confirmed.
 */
function ProjectMoveModal({ projects, onClose, onMoved }) {
  const active = projects.filter(p => !p.archivedAt)
  const [sourceId, setSourceId] = useState(String(active[0]?.id ?? ''))
  const [targetId, setTargetId] = useState(String(active.find(p => p.id !== active[0]?.id)?.id ?? ''))
  const [jobs, setJobs] = useState([])
  const [workflows, setWorkflows] = useState([])
  const [chosenJobs, setChosenJobs] = useState(new Set())
  const [chosenWorkflows, setChosenWorkflows] = useState(new Set())
  const [filter, setFilter] = useState('')
  const [copy, setCopy] = useState(false)
  const [plan, setPlan] = useState(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [done, setDone] = useState(null)

  const source = projects.find(p => String(p.id) === sourceId)
  const target = projects.find(p => String(p.id) === targetId)

  useEffect(() => {
    if (!source) return

    setChosenJobs(new Set())
    setChosenWorkflows(new Set())
    setPlan(null)

    Promise.all([
      api.patch('/jobs', listBody, inProject(source.slug)),
      api.patch('/workflows', listBody, inProject(source.slug)),
    ]).then(([jobResponse, workflowResponse]) => {
      setJobs(listOf(jobResponse))
      setWorkflows(listOf(workflowResponse))
    }).catch(err => setError(getApiErrorMessage(err, 'Failed to load the jobs of the source project')))
  }, [source?.slug]) // eslint-disable-line react-hooks/exhaustive-deps

  useEffect(() => setPlan(null), [targetId, chosenJobs, chosenWorkflows, copy])

  const term = filter.trim().toLowerCase()
  const shownJobs = useMemo(() => jobs.filter(j => !term || (j.displayName || j.jobNameInWorker || '').toLowerCase().includes(term)), [jobs, term])
  const shownWorkflows = useMemo(() => workflows.filter(w => !term || (w.name || '').toLowerCase().includes(term)), [workflows, term])

  const toggle = (setter) => (id) => setter(prev => {
    const next = new Set(prev)
    if (next.has(id)) next.delete(id)
    else next.add(id)
    return next
  })

  const request = () => ({
    sourceProjectId: Number(sourceId),
    targetProjectId: Number(targetId),
    jobIds: [...chosenJobs],
    workflowIds: [...chosenWorkflows],
    copyMissingDependencies: copy,
  })

  const call = async (action) => {
    setBusy(true)
    setError('')

    try {
      const response = await action(request())
      setPlan(response?.data ?? null)

      if (response?.isSuccess === false) setError(messageOf(response))

      return response
    } catch (err) {
      // A refused move answers with its plan, which lists the reasons.
      const data = err?.response?.data
      if (data?.data) setPlan(data.data)
      setError(data?.data ? '' : getApiErrorMessage(err, 'The move was refused'))
      return null
    } finally {
      setBusy(false)
    }
  }

  const move = async () => {
    const response = await call(projectService.move)

    if (response?.isSuccess !== false && response?.data?.moved) setDone(response.data)
  }

  const nothingChosen = chosenJobs.size === 0 && chosenWorkflows.size === 0

  if (done) {
    return (
      <FormModal title="Moved" onClose={onMoved} footer={<button className="btn-submit" onClick={onMoved}>Done</button>}>
        <p>
          {done.jobs.length} job(s) and {done.workflows.length} workflow(s) are now in <strong>{target?.name}</strong>, with
          {' '}{done.occurrences.toLocaleString()} execution(s) and {done.workflowRuns.toLocaleString()} run(s).
        </p>
        {done.warnings.length > 0 && <ul className="projects-warnings">{done.warnings.map(w => <li key={w}>{w}</li>)}</ul>}
      </FormModal>
    )
  }

  return (
    <FormModal
      title="Move jobs and workflows"
      onClose={onClose}
      wide
      footer={(
        <>
          <button className="btn-cancel" onClick={onClose}>Cancel</button>
          <button className="btn-cancel" onClick={() => call(projectService.planMove)} disabled={busy || nothingChosen || !target}>Check</button>
          <button className="btn-submit" onClick={move} disabled={busy || !plan?.canMove}>{busy ? 'Working…' : 'Move'}</button>
        </>
      )}
    >
      <FormError message={error} />

      <div className="projects-move-route">
        <div className="form-group">
          <label htmlFor="moveSource">From</label>
          <Select id="moveSource" className="form-input" value={sourceId} onChange={(e) => setSourceId(e.target.value)}>
            {active.map(p => <option key={p.id} value={p.id}>{p.name}</option>)}
          </Select>
        </div>
        <Icon name="arrow_forward" size={20} />
        <div className="form-group">
          <label htmlFor="moveTarget">To</label>
          <Select id="moveTarget" className="form-input" value={targetId} onChange={(e) => setTargetId(e.target.value)}>
            {active.filter(p => String(p.id) !== sourceId).map(p => <option key={p.id} value={p.id}>{p.name}</option>)}
          </Select>
        </div>
      </div>

      <input className="form-input" value={filter} onChange={(e) => setFilter(e.target.value)} placeholder="Filter jobs and workflows" aria-label="Filter jobs and workflows" />

      <div className="projects-move-lists">
        <fieldset>
          <legend>Workflows <span>({chosenWorkflows.size})</span></legend>
          {shownWorkflows.length === 0 && <p className="field-hint">None</p>}
          {shownWorkflows.map(w => (
            <label key={w.id} className="projects-check">
              <input type="checkbox" checked={chosenWorkflows.has(w.id)} onChange={() => toggle(setChosenWorkflows)(w.id)} />
              <span>{w.name}</span>
            </label>
          ))}
        </fieldset>
        <fieldset>
          <legend>Jobs <span>({chosenJobs.size})</span></legend>
          {shownJobs.length === 0 && <p className="field-hint">None</p>}
          {shownJobs.map(j => (
            <label key={j.id} className="projects-check">
              <input type="checkbox" checked={chosenJobs.has(j.id)} onChange={() => toggle(setChosenJobs)(j.id)} />
              <span>{j.displayName || j.jobNameInWorker}</span>
            </label>
          ))}
        </fieldset>
      </div>

      <label className="projects-check">
        <input type="checkbox" checked={copy} onChange={(e) => setCopy(e.target.checked)} />
        <span>Copy the secrets, AI connections, connector connections and calendars the target lacks. The source keeps its own.</span>
      </label>

      {plan && (
        <div className="projects-plan">
          <h3>{plan.canMove ? 'Ready to move' : 'Cannot move yet'}</h3>
          <p>
            {plan.jobs.length} job(s), {plan.workflows.length} workflow(s), {plan.occurrences.toLocaleString()} execution(s) and
            {' '}{plan.workflowRuns.toLocaleString()} run(s) move to <strong>{target?.name}</strong>.
          </p>

          {[...plan.workflows, ...plan.jobs].some(i => i.reason) && (
            <ul className="projects-plan-list">
              {[...plan.workflows, ...plan.jobs].filter(i => i.reason).map(i => <li key={i.id}><strong>{i.name}</strong> also moves: {i.reason}</li>)}
            </ul>
          )}

          {plan.dependencies.length > 0 && (
            <ul className="projects-plan-list">
              {plan.dependencies.map(d => (
                <li key={`${d.kind}-${d.name}`} className={`is-${STATUS_LABELS[d.status]?.replace(/[^a-z]/g, '')}`}>
                  {KIND_LABELS[d.kind]} <code>{d.name}</code>: {STATUS_LABELS[d.status]}
                </li>
              ))}
            </ul>
          )}

          {plan.blockers.length > 0 && (
            <ul className="projects-blockers">
              {plan.blockers.map((b, i) => <li key={i}><Icon name="block" size={16} /><span>{b.name ? <><strong>{b.name}</strong>: </> : null}{b.message}</span></li>)}
            </ul>
          )}

          {plan.warnings.length > 0 && <ul className="projects-warnings">{plan.warnings.map(w => <li key={w}>{w}</li>)}</ul>}
        </div>
      )}
    </FormModal>
  )
}

ProjectMoveModal.propTypes = {
  projects: PropTypes.array.isRequired,
  onClose: PropTypes.func.isRequired,
  onMoved: PropTypes.func.isRequired,
}

export default ProjectMoveModal
