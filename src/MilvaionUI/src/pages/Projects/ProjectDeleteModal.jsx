import { useEffect, useState } from 'react'
import PropTypes from 'prop-types'
import Icon from '../../components/Icon'
import projectService from '../../services/projectService'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { FormError, FormModal } from './projectUi'
import { messageOf } from './projectFormat'

const HISTORY_CAP = 100000

const count = (value) => (value >= HISTORY_CAP ? `${HISTORY_CAP.toLocaleString()}+` : (value ?? 0).toLocaleString())

/**
 * Deleting a project. An empty one goes at once. One that holds data must be archived first,
 * and its slug typed: everything in it is deleted with it, which cannot be undone.
 */
function ProjectDeleteModal({ project, onClose, onDeleted }) {
  const [detail, setDetail] = useState(null)
  const [typed, setTyped] = useState('')
  const [deleting, setDeleting] = useState(false)
  const [error, setError] = useState('')

  useEffect(() => {
    projectService.get(project.id)
      .then(response => setDetail(response?.data ?? null))
      .catch(err => setError(getApiErrorMessage(err, 'Failed to load the project')))
  }, [project.id])

  const usage = detail?.usage
  const empty = usage?.isEmpty === true
  const archived = !!project.archivedAt
  const canConfirm = usage && (empty || (archived && typed === project.slug))

  const remove = async () => {
    setDeleting(true)
    setError('')

    try {
      const response = await projectService.remove(project.id, empty ? undefined : typed)

      if (response?.isSuccess === false) {
        setError(messageOf(response))
        return
      }

      await onDeleted()
    } catch (err) {
      setError(getApiErrorMessage(err, 'Failed to delete the project'))
    } finally {
      setDeleting(false)
    }
  }

  return (
    <FormModal
      title={`Delete ${project.name}`}
      onClose={onClose}
      footer={(
        <>
          <button className="btn-cancel" onClick={onClose}>Cancel</button>
          <button className="btn-submit is-danger" onClick={remove} disabled={!canConfirm || deleting}>
            {deleting ? 'Deleting…' : empty ? 'Delete project' : 'Delete project and its data'}
          </button>
        </>
      )}
    >
      <FormError message={error} />

      {!usage ? <p className="field-hint">Counting what the project holds…</p> : empty ? (
        <p>This project holds nothing. Deleting it removes it and its memberships.</p>
      ) : (
        <>
          <div className="projects-danger">
            <Icon name="warning" size={20} />
            <span>Everything in this project is deleted with it. This cannot be undone. To keep jobs or workflows, move them to another project first.</span>
          </div>

          <ul className="projects-usage">
            <li><strong>{count(usage.jobs)}</strong> jobs</li>
            <li><strong>{count(usage.workflows)}</strong> workflows</li>
            <li><strong>{count(usage.occurrences)}</strong> executions</li>
            <li><strong>{count(usage.workflowRuns)}</strong> workflow runs</li>
            <li><strong>{count(usage.secrets)}</strong> secrets</li>
            <li><strong>{count(usage.apiKeys)}</strong> API keys</li>
            <li><strong>{count(usage.other)}</strong> connections, calendars, budgets, reports and channels</li>
          </ul>

          {!archived ? (
            <p className="field-hint">Archive the project first. An archived project is read-only and its schedules are paused, so you can check nothing still depends on it before deleting.</p>
          ) : (
            <div className="form-group">
              <label htmlFor="confirmSlug">Type <code>{project.slug}</code> to confirm</label>
              <input id="confirmSlug" className="form-input" value={typed} onChange={(e) => setTyped(e.target.value)} autoComplete="off" spellCheck={false} />
            </div>
          )}
        </>
      )}
    </FormModal>
  )
}

ProjectDeleteModal.propTypes = {
  project: PropTypes.object.isRequired,
  onClose: PropTypes.func.isRequired,
  onDeleted: PropTypes.func.isRequired,
}

export default ProjectDeleteModal
