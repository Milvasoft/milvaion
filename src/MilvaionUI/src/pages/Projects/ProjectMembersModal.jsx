import { useCallback, useEffect, useState } from 'react'
import PropTypes from 'prop-types'
import Icon from '../../components/Icon'
import Select from '../../components/Select'
import projectService from '../../services/projectService'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { FormError, FormModal } from './projectUi'
import { messageOf } from './projectFormat'

const SOURCE_LABELS = { 0: 'Local', 1: 'OIDC', 2: 'LDAP' }

/**
 * The members of a project and their project roles. Members that come from single sign-on are
 * shown read-only: they are replaced at every sign-in.
 */
function ProjectMembersModal({ project, canEdit, onClose, inline = false }) {
  const [members, setMembers] = useState([])
  const [roles, setRoles] = useState([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState('')
  const [search, setSearch] = useState('')
  const [candidates, setCandidates] = useState([])
  const [chosenUser, setChosenUser] = useState(null)
  const [chosenRole, setChosenRole] = useState('')
  const [busy, setBusy] = useState(false)

  const load = useCallback(async () => {
    try {
      const [memberResponse, roleResponse] = await Promise.all([
        projectService.getMembers(project.id),
        canEdit ? projectService.getRoleOptions() : Promise.resolve({ data: [] }),
      ])

      setMembers(memberResponse?.data ?? [])
      setRoles(roleResponse?.data ?? [])
      setChosenRole(prev => prev || String(roleResponse?.data?.[0]?.id ?? ''))
    } catch (err) {
      setError(getApiErrorMessage(err, 'Failed to load the members'))
    } finally {
      setLoading(false)
    }
  }, [project.id, canEdit])

  useEffect(() => {
    load()
  }, [load])

  useEffect(() => {
    if (!canEdit || chosenUser) return undefined

    const term = search.trim()

    if (term.length < 2) {
      setCandidates([])
      return undefined
    }

    const timer = setTimeout(async () => {
      try {
        const response = await projectService.findUsers(project.id, term)
        setCandidates(response?.data ?? [])
      } catch {
        setCandidates([])
      }
    }, 300)

    return () => clearTimeout(timer)
  }, [search, project.id, canEdit, chosenUser])

  const run = async (action) => {
    setBusy(true)
    setError('')

    try {
      const response = await action()

      if (response?.isSuccess === false) {
        setError(messageOf(response))
        return false
      }

      await load()
      return true
    } catch (err) {
      setError(getApiErrorMessage(err, 'The change was refused'))
      return false
    } finally {
      setBusy(false)
    }
  }

  const add = async () => {
    if (!chosenUser || !chosenRole) return

    if (await run(() => projectService.saveMember(project.id, chosenUser.id, Number(chosenRole)))) {
      setChosenUser(null)
      setSearch('')
      setCandidates([])
    }
  }

  const content = (
    <div className="projects-members">
      <FormError message={error} />

      {canEdit && (
        <div className="projects-member-add">
          <div className="projects-member-search">
            {chosenUser ? (
              <span className="projects-chip is-user">
                {chosenUser.userName}
                <button type="button" onClick={() => setChosenUser(null)} aria-label="Choose another user"><Icon name="close" size={14} /></button>
              </span>
            ) : (
              <input className="form-input" value={search} onChange={(e) => setSearch(e.target.value)} placeholder="Find a user by name or e-mail" aria-label="Find a user" />
            )}
            {!chosenUser && candidates.length > 0 && (
              <ul className="projects-member-candidates" role="listbox">
                {candidates.map(user => (
                  <li key={user.id}>
                    <button type="button" onClick={() => { setChosenUser(user); setCandidates([]) }}>
                      <strong>{user.userName}</strong>
                      {user.fullName && <span>{user.fullName}</span>}
                    </button>
                  </li>
                ))}
              </ul>
            )}
          </div>
          <Select className="form-input" value={chosenRole} onChange={(e) => setChosenRole(e.target.value)} aria-label="Project role">
            {roles.map(role => <option key={role.id} value={role.id}>{role.name}</option>)}
          </Select>
          <button type="button" className="create-btn" onClick={add} disabled={busy || !chosenUser || !chosenRole}>
            <Icon name="person_add" size={18} />
            <span>Add</span>
          </button>
        </div>
      )}

      {canEdit && roles.length === 0 && !loading && (
        <p className="field-hint">There is no role with the Project scope yet. Create one in Roles, with Scope set to Project.</p>
      )}

      {loading ? <p className="field-hint">Loading…</p> : members.length === 0 ? (
        <p className="projects-empty">
          No members yet.{project.slug === 'default' ? ' Everyone with a role works in the Default project; a membership adds a project role on top.' : ' Only super admins can work here until you add someone.'}
        </p>
      ) : (
        <table className="mv-table projects-members-table">
          <thead>
            <tr>
              <th>User</th>
              <th>Role</th>
              <th>Source</th>
              {canEdit && <th className="mv-table-actions" aria-label="Actions" />}
            </tr>
          </thead>
          <tbody>
            {members.map(member => {
              const local = member.source === 0

              return (
                <tr key={member.userId}>
                  <td>
                    <span className="mv-table-primary">{member.userName}</span>
                    {member.fullName && <span className="mv-table-muted">{member.fullName}</span>}
                  </td>
                  <td>
                    {canEdit && local ? (
                      <Select
                        className="form-input"
                        value={String(member.roleId)}
                        onChange={(e) => run(() => projectService.saveMember(project.id, member.userId, Number(e.target.value)))}
                        disabled={busy}
                        aria-label={`Role of ${member.userName}`}
                      >
                        {roles.some(r => r.id === member.roleId) ? null : <option value={member.roleId}>{member.roleName}</option>}
                        {roles.map(role => <option key={role.id} value={role.id}>{role.name}</option>)}
                      </Select>
                    ) : member.roleName}
                  </td>
                  <td>
                    <span className={`projects-chip${local ? '' : ' is-sso'}`} title={local ? 'Added here' : 'From single sign-on; replaced at every sign-in'}>{SOURCE_LABELS[member.source] ?? member.source}</span>
                  </td>
                  {canEdit && (
                    <td className="mv-table-actions">
                      {local && (
                        <button type="button" className="mv-action-btn intent-danger" title={`Remove ${member.userName}`} aria-label={`Remove ${member.userName}`} disabled={busy}
                          onClick={() => run(() => projectService.removeMember(project.id, member.userId))}>
                          <Icon name="person_remove" size={16} />
                        </button>
                      )}
                    </td>
                  )}
                </tr>
              )
            })}
          </tbody>
        </table>
      )}
    </div>
  )

  if (inline) return content

  return (
    <FormModal title={`Members of ${project.name}`} onClose={onClose} wide footer={<button className="btn-cancel" onClick={onClose}>Close</button>}>
      {content}
    </FormModal>
  )
}

ProjectMembersModal.propTypes = {
  project: PropTypes.object.isRequired,
  canEdit: PropTypes.bool,
  onClose: PropTypes.func,
  inline: PropTypes.bool,
}

export default ProjectMembersModal
