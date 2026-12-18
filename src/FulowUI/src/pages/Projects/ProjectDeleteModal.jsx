import { useEffect, useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation, Trans } from 'react-i18next'
import Icon from '../../components/Icon'
import projectService from '../../services/projectService'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { formatNumber } from '../../i18n/format'
import { FormError, FormModal } from './projectUi'
import { messageOf } from './projectFormat'

const HISTORY_CAP = 100000

const count = (value) => (value >= HISTORY_CAP ? `${formatNumber(HISTORY_CAP)}+` : formatNumber(value ?? 0))

/**
 * Deleting a project. An empty one goes at once. One that holds data must be archived first,
 * and its slug typed: everything in it is deleted with it, which cannot be undone.
 */
function ProjectDeleteModal({ project, onClose, onDeleted }) {
  const { t } = useTranslation('projects')
  const [detail, setDetail] = useState(null)
  const [typed, setTyped] = useState('')
  const [deleting, setDeleting] = useState(false)
  const [error, setError] = useState('')

  useEffect(() => {
    projectService.get(project.id)
      .then(response => setDetail(response?.data ?? null))
      .catch(err => setError(getApiErrorMessage(err, t('errors.loadOne'))))
  }, [project.id, t])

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

      reportToTour('project deleted')
      await onDeleted()
    } catch (err) {
      setError(getApiErrorMessage(err, t('errors.delete')))
    } finally {
      setDeleting(false)
    }
  }

  return (
    <FormModal
      title={t('delete.title', { name: project.name })}
      onClose={onClose}
      scope="projects.delete-form"
      footer={(
        <>
          <button className="btn-cancel" onClick={onClose}>{t('common:actions.cancel')}</button>
          <button className="btn-submit is-danger" data-tour="projects.delete-confirm" onClick={remove} disabled={!canConfirm || deleting}>
            {deleting ? t('common:state.deleting') : empty ? t('delete.deleteProject') : t('delete.deleteWithData')}
          </button>
        </>
      )}
    >
      <FormError message={error} />

      {!usage ? <p className="field-hint">{t('delete.counting')}</p> : empty ? (
        <p>{t('delete.emptyText')}</p>
      ) : (
        <>
          <div className="projects-danger">
            <Icon name="warning" size={20} />
            <span>{t('delete.danger')}</span>
          </div>

          <ul className="projects-usage">
            {[
              ['jobs', usage.jobs],
              ['workflows', usage.workflows],
              ['executions', usage.occurrences],
              ['workflowRuns', usage.workflowRuns],
              ['secrets', usage.secrets],
              ['apiKeys', usage.apiKeys],
              ['other', usage.other],
            ].map(([key, value]) => (
              <li key={key}><Trans t={t} i18nKey={`delete.usage.${key}`} values={{ value: count(value) }} components={{ b: <strong /> }} /></li>
            ))}
          </ul>

          {!archived ? (
            <p className="field-hint">{t('delete.archiveFirst')}</p>
          ) : (
            <div className="form-group">
              <label htmlFor="confirmSlug"><Trans t={t} i18nKey="delete.typeToConfirm" values={{ slug: project.slug }} components={{ code: <code /> }} /></label>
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
