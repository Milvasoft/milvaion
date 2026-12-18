import { useCallback, useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'
import Modal from '../../components/Modal'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { formatDateTimeIntl, formatNumber } from '../../i18n/format'
import TableActions, { ActionButton } from '../../components/TableActions'
import { TableFooter } from '../../components/TableParts'
import { PageHeader } from '../Settings/SettingsHubParts'
import { ProjectBadge } from '../../components/ProjectSwitcher'
import { useProjects } from '../../contexts/ProjectContext'
import projectService from '../../services/projectService'
import { userCan } from '../../utils/permissions'
import { messageOf } from './projectFormat'
import ProjectFormModal from './ProjectFormModal'
import ProjectMembersModal from './ProjectMembersModal'
import ProjectDeleteModal from './ProjectDeleteModal'
import ProjectMoveModal from './ProjectMoveModal'
import '../UserManagement/RoleList.css'
import './Projects.css'

// Where the projects switch comes from, as keys of its explanation.
const SOURCE_TEXT = {
  0: 'source.off',
  1: 'source.on',
  2: 'source.config',
}

/**
 * The Projects section of the settings hub. Project managers see every project; a member who
 * may manage the members of the current project sees that project's members only.
 */
function ProjectList() {
  const { t } = useTranslation('projects')
  const projects = useProjects()
  const canList = userCan('ProjectManagement.List')
  const canCreate = userCan('ProjectManagement.Create')
  const canUpdate = userCan('ProjectManagement.Update')
  const canArchive = userCan('ProjectManagement.Archive')
  const canDelete = userCan('ProjectManagement.Delete')
  const canMove = userCan('ProjectManagement.Move')

  const [list, setList] = useState([])
  const [loading, setLoading] = useState(canList)
  const [error, setError] = useState(null)
  const [switching, setSwitching] = useState(false)

  const [editing, setEditing] = useState(null)
  const [membersOf, setMembersOf] = useState(null)
  const [deleting, setDeleting] = useState(null)
  const [moving, setMoving] = useState(false)

  const { modalProps, showConfirm, showSuccess, showError } = useModal()

  const load = useCallback(async () => {
    if (!canList) return

    try {
      setError(null)
      const response = await projectService.getAll(true)
      setList(response?.data ?? [])
    } catch (err) {
      setError(getApiErrorMessage(err, t('errors.load')))
    } finally {
      setLoading(false)
    }
  }, [canList, t])

  useEffect(() => {
    load()
  }, [load])

  const afterChange = async () => {
    await Promise.all([load(), projects.reload()])
  }

  const toggleFeature = async () => {
    const turnOn = !projects.enabled
    const confirmed = await showConfirm(
      turnOn
        ? t('feature.turnOnMessage')
        : t('feature.turnOffMessage'),
      turnOn ? t('feature.turnOnTitle') : t('feature.turnOffTitle'),
      turnOn ? t('feature.turnOn') : t('feature.turnOff'),
      t('common:actions.cancel')
    )

    if (!confirmed) return

    setSwitching(true)

    try {
      const response = await projectService.setEnabled(turnOn)

      if (response?.isSuccess === false) {
        await showError(messageOf(response))
        return
      }

      reportToTour(turnOn ? 'projects turned on' : 'projects turned off')
      await afterChange()
    } catch (err) {
      await showError(getApiErrorMessage(err, t('errors.toggle')))
    } finally {
      setSwitching(false)
    }
  }

  const toggleArchive = async (project) => {
    const archive = !project.archivedAt
    const confirmed = await showConfirm(
      archive
        ? t('archive.archiveMessage', { name: project.name })
        : t('archive.restoreMessage', { name: project.name }),
      archive ? t('archive.archiveTitle') : t('archive.restoreTitle'),
      archive ? t('archive.archive') : t('archive.restore'),
      t('common:actions.cancel')
    )

    if (!confirmed) return

    try {
      const response = archive ? await projectService.archive(project.id) : await projectService.restore(project.id)

      if (response?.isSuccess === false) {
        await showError(messageOf(response))
        return
      }

      reportToTour(archive ? 'project archived' : 'project restored')
      await afterChange()
      await showSuccess(archive ? t('toast.archived') : t('toast.restored'))
    } catch (err) {
      await showError(getApiErrorMessage(err, t('errors.change')))
    }
  }

  const featureCard = (projects.isSuperAdmin || canList) && (
    <div className={`projects-feature${projects.enabled ? ' is-on' : ''}`}>
      <Icon name={projects.enabled ? 'toggle_on' : 'toggle_off'} size={28} />
      <div className="projects-feature-text">
        <strong>{projects.enabled ? t('feature.on') : t('feature.off')}</strong>
        <span>{SOURCE_TEXT[projects.source] ? t(SOURCE_TEXT[projects.source]) : ''}</span>
        {!projects.enabled && list.length > 1 && <span>{t('feature.hiddenNote')}</span>}
      </div>
      {projects.isSuperAdmin && projects.source !== 2 && (
        <button type="button" className="create-btn projects-feature-btn" data-tour="projects.toggle-feature" onClick={toggleFeature} disabled={switching}>
          {switching ? t('common:state.saving') : projects.enabled ? t('feature.turnOff') : t('feature.turnOn')}
        </button>
      )}
    </div>
  )

  // A member who manages the members of the project they work in.
  if (!canList) {
    const current = projects.current

    return (
      <div className="page role-list projects-page">
        <PageHeader icon="folder_shared" title={t('title')} />
        {current && (
          <div className="projects-own">
            <div className="projects-own-head">
              <ProjectBadge project={current} />
              <div>
                <strong>{current.name}</strong>
                <span className="mv-table-muted">{current.slug}{current.role ? ` · ${t('youAre', { role: current.role })}` : ''}</span>
              </div>
            </div>
            <ProjectMembersModal inline project={{ id: current.id, name: current.name, slug: current.slug }} canEdit={userCan('ProjectMemberManagement.Update')} />
          </div>
        )}
      </div>
    )
  }

  if (loading) return <SkeletonTable rows={5} columns={5} />
  if (error) return <div className="error">{error}</div>

  return (
    <div className="page role-list projects-page">
      <Modal {...modalProps} />

      <PageHeader icon="folder_shared" title={t('title')} count={list.length}>
        {canMove && list.length > 1 && (
          <button className="create-btn is-secondary" data-tour="projects.move" onClick={() => setMoving(true)}>
            <Icon name="drive_file_move" size={18} />
            <span>{t('moveJobs')}</span>
          </button>
        )}
        {canCreate && (
          <button className="create-btn" onClick={() => setEditing({})} data-tour="projects.new">
            <Icon name="add" size={18} />
            <span>{t('newProject')}</span>
          </button>
        )}
      </PageHeader>

      {featureCard}

      <div className="mv-table-card">
        <div className="mv-table-scroll">
          <table className="mv-table projects-table">
            <thead>
              <tr>
                <th>{t('columns.project')}</th>
                <th className="num">{t('columns.members')}</th>
                <th className="num">{t('columns.jobs')}</th>
                <th className="num">{t('columns.workflows')}</th>
                <th>{t('common:fields.status')}</th>
                <th className="mv-table-actions">{t('common:fields.actions')}</th>
              </tr>
            </thead>
            <tbody>
              {list.map(project => (
                <tr key={project.id} className={`mv-table-row${project.archivedAt ? ' is-archived' : ''}`}>
                  <td>
                    <div className="projects-name-cell">
                      <ProjectBadge project={project} />
                      <div>
                        <span className="mv-table-primary">{project.name}</span>
                        <span className="mv-table-muted"><code>{project.slug}</code>{project.description ? ` · ${project.description}` : ''}</span>
                      </div>
                    </div>
                  </td>
                  <td className="num" data-label={t('columns.members')}>{project.isDefault ? <span title={t('defaultMembersTitle')}>{t('defaultMembers', { members: formatNumber(project.memberCount) })}</span> : formatNumber(project.memberCount)}</td>
                  <td className="num" data-label={t('columns.jobs')}>{formatNumber(project.usage?.jobs)}</td>
                  <td className="num" data-label={t('columns.workflows')}>{formatNumber(project.usage?.workflows)}</td>
                  <td>
                    {project.isDefault && <span className="projects-chip">{t('chips.default')}</span>}
                    {project.archivedAt
                      ? <span className="projects-chip is-archived" title={formatDateTimeIntl(project.archivedAt)}>{t('chips.archived')}</span>
                      : !project.isDefault && <span className="projects-chip is-active">{t('common:values.active')}</span>}
                  </td>
                  <td className="mv-table-actions">
                    <TableActions>
                      <ActionButton intent="primary" icon="group" title={t('membersAction')} data-tour="projects.members" onClick={() => setMembersOf(project)} />
                      {canUpdate && <ActionButton intent="edit" icon="edit" title={t('common:actions.edit')} onClick={() => setEditing(project)} />}
                      {canArchive && !project.isDefault && (
                        <ActionButton intent="edit" icon={project.archivedAt ? 'unarchive' : 'archive'} title={project.archivedAt ? t('archive.restore') : t('archive.archive')} data-tour="projects.archive" onClick={() => toggleArchive(project)} />
                      )}
                      {canDelete && !project.isDefault && <ActionButton intent="danger" icon="delete" title={t('common:actions.delete')} onClick={() => setDeleting(project)} />}
                    </TableActions>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        <TableFooter totalCount={list.length} noun={t('noun')} />
      </div>

      {editing && (
        <ProjectFormModal
          project={editing.id ? editing : null}
          onClose={() => setEditing(null)}
          onSaved={async (created) => {
            setEditing(null)
            await afterChange()
            await showSuccess(created ? t('toast.created') : t('toast.updated'))
          }}
        />
      )}

      {membersOf && (
        <ProjectMembersModal project={membersOf} canEdit={canUpdate} onClose={() => { setMembersOf(null); load() }} />
      )}

      {deleting && (
        <ProjectDeleteModal
          project={deleting}
          onClose={() => setDeleting(null)}
          onDeleted={async () => {
            setDeleting(null)
            await afterChange()
            await showSuccess(t('toast.deleted'))
          }}
        />
      )}

      {moving && (
        <ProjectMoveModal
          projects={list}
          onClose={() => setMoving(false)}
          onMoved={async () => {
            setMoving(false)
            await afterChange()
          }}
        />
      )}
    </div>
  )
}

export default ProjectList
