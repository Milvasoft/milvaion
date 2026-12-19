import { useEffect, useMemo, useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation, Trans } from 'react-i18next'
import Icon from '../../components/Icon'
import Select from '../../components/Select'
import api from '../../services/api'
import projectService, { inProject } from '../../services/projectService'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { formatNumber } from '../../i18n/format'
import { FormError, FormModal } from './projectUi'
import { listOf, messageOf } from './projectFormat'

// Values of the API enums, as keys of their labels.
const KINDS = ['job', 'workflow', 'secret', 'aiConnection', 'connectorConnection', 'connector', 'calendar', 'notificationChannel']
const STATUSES = ['inTarget', 'copied', 'missing', 'instanceWide']
// Class names of the statuses, kept apart from the labels so the styling does not depend on the language.
const STATUS_CLASSES = ['inthetarget', 'copied', 'missing', 'instancewide']

const listBody = { pageNumber: 1, rowCount: 1000, sorting: { sortBy: 'Id', type: 1 } }

/**
 * Moving jobs and workflows to another project. The plan comes first: what moves along, what the
 * moved resources need in the target, and what stops the move. Nothing changes until it is confirmed.
 */
function ProjectMoveModal({ projects, onClose, onMoved }) {
  const { t } = useTranslation('projects')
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
    }).catch(err => setError(getApiErrorMessage(err, t('errors.loadJobs'))))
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
      setError(data?.data ? '' : getApiErrorMessage(err, t('errors.moveRefused')))
      return null
    } finally {
      setBusy(false)
    }
  }

  const move = async () => {
    const response = await call(projectService.move)

    if (response?.isSuccess !== false && response?.data?.moved) {
      reportToTour('jobs and workflows moved')
      setDone(response.data)
    }
  }

  const nothingChosen = chosenJobs.size === 0 && chosenWorkflows.size === 0

  if (done) {
    return (
      <FormModal title={t('move.movedTitle')} onClose={onMoved} footer={<button className="btn-submit" onClick={onMoved}>{t('common:actions.done')}</button>}>
        <p>
          <Trans
            t={t}
            i18nKey="move.done"
            values={{
              jobs: formatNumber(done.jobs.length),
              workflows: formatNumber(done.workflows.length),
              executions: formatNumber(done.occurrences),
              runs: formatNumber(done.workflowRuns),
              target: target?.name
            }}
            components={{ b: <strong /> }}
          />
        </p>
        {done.warnings.length > 0 && <ul className="projects-warnings">{done.warnings.map(w => <li key={w}>{w}</li>)}</ul>}
      </FormModal>
    )
  }

  return (
    <FormModal
      title={t('move.title')}
      onClose={onClose}
      wide
      scope="projects.move-form"
      footer={(
        <>
          <button className="btn-cancel" onClick={onClose}>{t('common:actions.cancel')}</button>
          <button className="btn-cancel" onClick={() => call(projectService.planMove)} data-tour="projects.move-check" disabled={busy || nothingChosen || !target}>{t('move.check')}</button>
          <button className="btn-submit" onClick={move} data-tour="projects.move-run" disabled={busy || !plan?.canMove}>{busy ? t('move.working') : t('move.move')}</button>
        </>
      )}
    >
      <FormError message={error} />

      <div className="projects-move-route">
        <div className="form-group">
          <label htmlFor="moveSource">{t('move.from')}</label>
          <Select id="moveSource" className="form-input" value={sourceId} onChange={(e) => setSourceId(e.target.value)}>
            {active.map(p => <option key={p.id} value={p.id}>{p.name}</option>)}
          </Select>
        </div>
        <Icon name="arrow_forward" size={20} />
        <div className="form-group">
          <label htmlFor="moveTarget">{t('move.to')}</label>
          <Select id="moveTarget" className="form-input" value={targetId} onChange={(e) => setTargetId(e.target.value)}>
            {active.filter(p => String(p.id) !== sourceId).map(p => <option key={p.id} value={p.id}>{p.name}</option>)}
          </Select>
        </div>
      </div>

      <input className="form-input" value={filter} onChange={(e) => setFilter(e.target.value)} placeholder={t('move.filter')} aria-label={t('move.filter')} />

      <div className="projects-move-lists">
        <fieldset>
          <legend>{t('move.workflows')} <span>({chosenWorkflows.size})</span></legend>
          {shownWorkflows.length === 0 && <p className="field-hint">{t('common:state.none')}</p>}
          {shownWorkflows.map(w => (
            <label key={w.id} className="projects-check">
              <input type="checkbox" checked={chosenWorkflows.has(w.id)} onChange={() => toggle(setChosenWorkflows)(w.id)} />
              <span>{w.name}</span>
            </label>
          ))}
        </fieldset>
        <fieldset>
          <legend>{t('move.jobs')} <span>({chosenJobs.size})</span></legend>
          {shownJobs.length === 0 && <p className="field-hint">{t('common:state.none')}</p>}
          {shownJobs.map(j => (
            <label key={j.id} className="projects-check">
              <input type="checkbox" checked={chosenJobs.has(j.id)} onChange={() => toggle(setChosenJobs)(j.id)} />
              <span>{j.displayName || j.jobNameInWorker}</span>
            </label>
          ))}
        </fieldset>
      </div>

      <label className="projects-check mv-switch">
        <input type="checkbox" checked={copy} onChange={(e) => setCopy(e.target.checked)} />
        <span>{t('move.copyMissing')}</span>
      </label>

      {plan && (
        <div className="projects-plan">
          <h3>{plan.canMove ? t('move.ready') : t('move.notReady')}</h3>
          <p>
            <Trans
              t={t}
              i18nKey="move.plan"
              values={{
                jobs: formatNumber(plan.jobs.length),
                workflows: formatNumber(plan.workflows.length),
                executions: formatNumber(plan.occurrences),
                runs: formatNumber(plan.workflowRuns),
                target: target?.name
              }}
              components={{ b: <strong /> }}
            />
          </p>

          {[...plan.workflows, ...plan.jobs].some(i => i.reason) && (
            <ul className="projects-plan-list">
              {[...plan.workflows, ...plan.jobs].filter(i => i.reason).map(i => <li key={i.id}><Trans t={t} i18nKey="move.alsoMoves" values={{ name: i.name, reason: i.reason }} components={{ b: <strong /> }} /></li>)}
            </ul>
          )}

          {plan.dependencies.length > 0 && (
            <ul className="projects-plan-list">
              {plan.dependencies.map(d => (
                <li key={`${d.kind}-${d.name}`} className={`is-${STATUS_CLASSES[d.status]}`}>
                  <Trans
                    t={t}
                    i18nKey="move.dependency"
                    values={{
                      kind: KINDS[d.kind] ? t(`move.kinds.${KINDS[d.kind]}`) : d.kind,
                      name: d.name,
                      status: STATUSES[d.status] ? t(`move.statuses.${STATUSES[d.status]}`) : d.status
                    }}
                    components={{ code: <code /> }}
                  />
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
