import { useCallback, useEffect, useState } from 'react'
import Icon from '../../components/Icon'
import Modal from '../../components/Modal'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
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

const SOURCE_TEXT = {
  0: 'Off until a super admin turns it on here.',
  1: 'Turned on here by a super admin.',
  2: 'Set by MilvaionConfig:Projects:Enabled in the configuration, which wins over this switch.',
}

/**
 * The Projects section of the settings hub. Project managers see every project; a member who
 * may manage the members of the current project sees that project's members only.
 */
function ProjectList() {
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
      setError(getApiErrorMessage(err, 'Failed to load the projects'))
    } finally {
      setLoading(false)
    }
  }, [canList])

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
        ? 'Every request will run in a project. Users keep working in the Default project with their roles; other projects are entered through memberships.'
        : 'Everyone will work in the Default project only. Other projects keep their data but nobody sees it until projects are turned on again, and their schedules keep running.',
      turnOn ? 'Turn projects on' : 'Turn projects off',
      turnOn ? 'Turn on' : 'Turn off',
      'Cancel'
    )

    if (!confirmed) return

    setSwitching(true)

    try {
      const response = await projectService.setEnabled(turnOn)

      if (response?.isSuccess === false) {
        await showError(messageOf(response))
        return
      }

      await afterChange()
    } catch (err) {
      await showError(getApiErrorMessage(err, 'Failed to change the switch'))
    } finally {
      setSwitching(false)
    }
  }

  const toggleArchive = async (project) => {
    const archive = !project.archivedAt
    const confirmed = await showConfirm(
      archive
        ? `"${project.name}" becomes read-only and its schedules pause. Running work finishes. You can restore it later.`
        : `"${project.name}" becomes writable again and its schedules resume; each job's missed run policy decides what happens to the runs it missed.`,
      archive ? 'Archive project' : 'Restore project',
      archive ? 'Archive' : 'Restore',
      'Cancel'
    )

    if (!confirmed) return

    try {
      const response = archive ? await projectService.archive(project.id) : await projectService.restore(project.id)

      if (response?.isSuccess === false) {
        await showError(messageOf(response))
        return
      }

      await afterChange()
      await showSuccess(archive ? 'Project archived' : 'Project restored')
    } catch (err) {
      await showError(getApiErrorMessage(err, 'Failed to change the project'))
    }
  }

  const featureCard = (projects.isSuperAdmin || canList) && (
    <div className={`projects-feature${projects.enabled ? ' is-on' : ''}`}>
      <Icon name={projects.enabled ? 'toggle_on' : 'toggle_off'} size={28} />
      <div className="projects-feature-text">
        <strong>Projects are {projects.enabled ? 'on' : 'off'}</strong>
        <span>{SOURCE_TEXT[projects.source] ?? ''}</span>
        {!projects.enabled && list.length > 1 && <span>Projects other than Default keep their data while projects are off, hidden from everyone.</span>}
      </div>
      {projects.isSuperAdmin && projects.source !== 2 && (
        <button type="button" className="create-btn projects-feature-btn" onClick={toggleFeature} disabled={switching}>
          {switching ? 'Saving…' : projects.enabled ? 'Turn off' : 'Turn on'}
        </button>
      )}
    </div>
  )

  // A member who manages the members of the project they work in.
  if (!canList) {
    const current = projects.current

    return (
      <div className="page role-list projects-page">
        <PageHeader icon="folder_shared" title="Projects" />
        {current && (
          <div className="projects-own">
            <div className="projects-own-head">
              <ProjectBadge project={current} />
              <div>
                <strong>{current.name}</strong>
                <span className="mv-table-muted">{current.slug}{current.role ? ` · you are ${current.role}` : ''}</span>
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

      <PageHeader icon="folder_shared" title="Projects" count={list.length}>
        {canMove && list.length > 1 && (
          <button className="create-btn is-secondary" onClick={() => setMoving(true)}>
            <Icon name="drive_file_move" size={18} />
            <span>Move jobs</span>
          </button>
        )}
        {canCreate && (
          <button className="create-btn" onClick={() => setEditing({})}>
            <Icon name="add" size={18} />
            <span>New project</span>
          </button>
        )}
      </PageHeader>

      {featureCard}

      <div className="mv-table-card">
        <div className="mv-table-scroll">
          <table className="mv-table projects-table">
            <thead>
              <tr>
                <th>Project</th>
                <th className="num">Members</th>
                <th className="num">Jobs</th>
                <th className="num">Workflows</th>
                <th>Status</th>
                <th className="mv-table-actions">Actions</th>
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
                  <td className="num" data-label="Members">{project.isDefault ? <span title="Everyone with a role works in the Default project; members add a project role there">all + {project.memberCount}</span> : project.memberCount}</td>
                  <td className="num" data-label="Jobs">{project.usage?.jobs ?? '—'}</td>
                  <td className="num" data-label="Workflows">{project.usage?.workflows ?? '—'}</td>
                  <td>
                    {project.isDefault && <span className="projects-chip">Default</span>}
                    {project.archivedAt
                      ? <span className="projects-chip is-archived" title={new Date(project.archivedAt).toLocaleString()}>Archived</span>
                      : !project.isDefault && <span className="projects-chip is-active">Active</span>}
                  </td>
                  <td className="mv-table-actions">
                    <TableActions>
                      <ActionButton intent="primary" icon="group" title="Members" onClick={() => setMembersOf(project)} />
                      {canUpdate && <ActionButton intent="edit" icon="edit" title="Edit" onClick={() => setEditing(project)} />}
                      {canArchive && !project.isDefault && (
                        <ActionButton intent="edit" icon={project.archivedAt ? 'unarchive' : 'archive'} title={project.archivedAt ? 'Restore' : 'Archive'} onClick={() => toggleArchive(project)} />
                      )}
                      {canDelete && !project.isDefault && <ActionButton intent="danger" icon="delete" title="Delete" onClick={() => setDeleting(project)} />}
                    </TableActions>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        <TableFooter totalCount={list.length} noun="projects" />
      </div>

      {editing && (
        <ProjectFormModal
          project={editing.id ? editing : null}
          onClose={() => setEditing(null)}
          onSaved={async (created) => {
            setEditing(null)
            await afterChange()
            await showSuccess(created ? 'Project created' : 'Project updated')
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
            await showSuccess('Project deleted')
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
