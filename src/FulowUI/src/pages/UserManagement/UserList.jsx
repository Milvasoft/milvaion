import { useState, useEffect, useCallback, useRef } from 'react'
import { useTranslation } from 'react-i18next'
import { t as translate } from '../../i18n'
import userService from '../../services/userService'
import roleService from '../../services/roleService'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import Modal from '../../components/Modal'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import AuditInfoCard from '../../components/AuditInfoCard'
import Pagination from '../../components/Pagination'
import TableActions, { ActionButton } from '../../components/TableActions'
import { TableFooter } from '../../components/TableParts'
import { ListToolbar, ListSearch } from '../../components/ListPage'
import './UserList.css'
import { PageHeader } from '../Settings/SettingsHubParts'

// Notification (AlertType) options for the multi-select, mirroring Fulow.Domain.Enums.AlertType.
// Values are the numeric enum members the API stores/accepts; "All" (0) means every alert type.
const NOTIFICATION_OPTIONS = [
  { value: 0, name: 'All' },
  { value: 1, name: 'JobDispatcherMemoryUsageCritical' },
  { value: 2, name: 'DatabaseConnectionFailed' },
  { value: 3, name: 'ZombieOccurrenceDetected' },
  { value: 4, name: 'JobAutoDisabled' },
  { value: 5, name: 'QueueDepthCritical' },
  { value: 6, name: 'WorkerDisconnected' },
  { value: 7, name: 'RedisConnectionFailed' },
  { value: 8, name: 'RabbitMQConnectionFailed' },
  { value: 9, name: 'JobExecutionFailed' },
  { value: 10, name: 'UnknownException' },
  { value: 11, name: 'FailedOccurrenceReceived' },
  { value: 12, name: 'ServiceDegraded' },
  { value: 13, name: 'MemoryLeakDetected' },
  { value: 14, name: 'ApiKeyExpiring' },
  { value: 15, name: 'ApiKeyExpired' },
  { value: 16, name: 'JobMisfired' },
  { value: 17, name: 'AiBudgetReached' },
  { value: 18, name: 'WorkflowDeadlineMissed' },
  { value: 19, name: 'AgentReport' }
]

const NOTIFICATION_NAME_TO_VALUE = Object.fromEntries(NOTIFICATION_OPTIONS.map(o => [o.name, o.value]))

// The API may return these as numbers or as their enum names depending on serialization; normalize to numbers.
const normalizeNotifications = (list) =>
  (list || [])
    .map(n => (typeof n === 'number' ? n : NOTIFICATION_NAME_TO_VALUE[n]))
    .filter(n => n !== undefined && n !== null)

// "JobExecutionFailed" -> "Job Execution Failed"; the translated name when there is one.
const humanizeNotification = (name) =>
  translate(`settings:alertTypes.${name}`, {
    defaultValue: name.replace(/([a-z0-9])([A-Z])/g, '$1 $2').replace(/([A-Z]+)([A-Z][a-z])/g, '$1 $2'),
  })

// Maps the ExternalProvider enum (number or name) to a label and whether the record is externally managed.
function providerMeta(p) {
  const map = {
    0: 'local', Local: 'local',
    1: 'oidc', Oidc: 'oidc',
    2: 'ldap', Ldap: 'ldap'
  }
  const kind = map[p] ?? 'local'
  return { label: translate(`users:providers.${kind}`), external: kind !== 'local' }
}

function UserList() {
  const { t } = useTranslation('users')
  const [users, setUsers] = useState([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const [searchTerm, setSearchTerm] = useState('')
  const [debouncedSearchTerm, setDebouncedSearchTerm] = useState('')
  const [currentPage, setCurrentPage] = useState(1)
  const [pageSize, setPageSize] = useState(20)
  const [totalCount, setTotalCount] = useState(0)

  // Form state
  const [showFormModal, setShowFormModal] = useState(false)
  const [editingUser, setEditingUser] = useState(null)
  const [formData, setFormData] = useState({
    userName: '', email: '', name: '', surname: '', password: '', confirmPassword: '',
    roleIdList: [], allowedNotifications: []
  })
  const [formLoading, setFormLoading] = useState(false)
  const [formError, setFormError] = useState('')

  // Roles
  const [allRoles, setAllRoles] = useState([])
  const [rolesLoading, setRolesLoading] = useState(false)

  const { modalProps, showConfirm, showSuccess, showError } = useModal()

  useEffect(() => {
    const timer = setTimeout(() => {
      setDebouncedSearchTerm(searchTerm)
      setCurrentPage(1)
    }, 500)
    return () => clearTimeout(timer)
  }, [searchTerm])

  const loadUsers = useCallback(async (showLoading = false) => {
    try {
      if (showLoading) setLoading(true)
      setError(null)

      const requestBody = {
        pageNumber: currentPage,
        rowCount: pageSize
      }

      if (debouncedSearchTerm) {
        requestBody.filtering = {
          criterias: [
            {
              filterBy: 'UserName',
              value: debouncedSearchTerm,
              type: 1 // Contains
            }
          ]
        }
      }

      const response = await userService.getAll(requestBody)
      const data = response?.data?.data || response?.data || []
      const total = response?.data?.totalDataCount || response?.totalDataCount || 0

      setUsers(data)
      setTotalCount(total)
    } catch (err) {
      setError(getApiErrorMessage(err, translate('users:users.loadFailed')))
      console.error(err)
    } finally {
      if (showLoading) setLoading(false)
    }
  }, [currentPage, pageSize, debouncedSearchTerm])

  // Only the first load swaps the page for a skeleton; a search or page change refreshes in
  // place so the search box keeps its focus while typing.
  const loadedOnce = useRef(false)
  useEffect(() => {
    loadUsers(!loadedOnce.current)
    loadedOnce.current = true
  }, [loadUsers])

  const loadRoles = async () => {
    if (allRoles.length > 0) return
    setRolesLoading(true)
    try {
      const response = await roleService.getAll({ pageNumber: 1, rowCount: 100000 })
      const data = response?.data?.data || response?.data || []
      setAllRoles(data)
    } catch (err) {
      console.error('Failed to load roles', err)
    } finally {
      setRolesLoading(false)
    }
  }

  const handleCreate = async () => {
    await loadRoles()
    setEditingUser(null)
    setFormData({
      userName: '', email: '', name: '', surname: '', password: '', confirmPassword: '',
      roleIdList: [], allowedNotifications: []
    })
    setFormError('')
    setShowFormModal(true)
  }

  const handleEdit = async (user) => {
    await loadRoles()
    setFormError('')

    try {
      const response = await userService.getById(user.id)
      const detail = response?.data || response

      setEditingUser(detail)
      setFormData({
        userName: detail.userName || '',
        email: detail.email || '',
        name: detail.name || '',
        surname: detail.surname || '',
        password: '',
        confirmPassword: '',
        roleIdList: detail.roles?.map(r => r.id) || [],
        allowedNotifications: normalizeNotifications(detail.allowedNotifications),
        lockout: !!detail.isLocked
      })
      setShowFormModal(true)
    } catch (err) {
      await showError(t('users.loadDetailFailed'))
      console.error(err)
    }
  }

  const handleDelete = async (id) => {
    const confirmed = await showConfirm(
      t('users.delete.confirm'),
      t('users.delete.title'),
      t('common:actions.delete'),
      t('common:actions.cancel')
    )
    if (!confirmed) return

    try {
      const response = await userService.delete(id)
      if (response?.isSuccess === false) {
        const message = response.messages?.[0]?.message || t('users.delete.failed')
        await showError(message)
        return
      }
      reportToTour('user deleted')
      await loadUsers(true)
      await showSuccess(t('users.delete.success'))
    } catch (err) {
      await showError(t('users.delete.failedRetry'))
      console.error(err)
    }
  }

  const handleFormSubmit = async () => {
    if (!editingUser) {
      if (!formData.userName.trim()) { setFormError(t('users.form.errors.userNameRequired')); return }
      if (!formData.password.trim()) { setFormError(t('users.form.errors.passwordRequired')); return }
    }

    if (formData.password && formData.password !== formData.confirmPassword) {
      setFormError(t('users.form.errors.passwordMismatch')); return
    }

    setFormLoading(true)
    setFormError('')

    try {
      if (editingUser) {
        const updatedFields = ['name', 'surname', 'roleIdList', 'allowedNotifications']
        if (formData.password) updatedFields.push('newPassword')
        if (isExternalUser && formData.lockout !== !!editingUser.isLocked) updatedFields.push('lockout')

        const updateData = {
          name: formData.name,
          surname: formData.surname,
          roleIdList: formData.roleIdList,
          allowedNotifications: formData.allowedNotifications,
          lockout: formData.lockout
        }
        if (formData.password) updateData.newPassword = formData.password

        const response = await userService.update(editingUser.id, updateData, updatedFields)
        if (response?.isSuccess === false) {
          setFormError(response.messages?.[0]?.message || t('users.form.errors.updateFailed'))
          setFormLoading(false)
          return
        }
        setShowFormModal(false)
        setFormLoading(false)
        reportToTour('user saved')
        loadUsers(true)
        await showSuccess(t('users.form.updated'))
      } else {
        const response = await userService.create({
          userName: formData.userName,
          email: formData.email,
          name: formData.name,
          surname: formData.surname,
          password: formData.password,
          roleIdList: formData.roleIdList,
          allowedNotifications: formData.allowedNotifications
        })
        if (response?.isSuccess === false) {
          setFormError(response.messages?.[0]?.message || t('users.form.errors.createFailed'))
          setFormLoading(false)
          return
        }
        setShowFormModal(false)
        setFormLoading(false)
        reportToTour('user saved')
        loadUsers(true)
        await showSuccess(t('users.form.created'))
      }
    } catch (err) {
      setFormError(err.response?.data?.messages?.[0]?.message || t('common:errors.generic'))
      setFormLoading(false)
      console.error(err)
    }
  }

  const handleResetTwoFactor = async () => {
    const confirmed = await showConfirm(
      t('users.form.twoFactor.confirm', { name: editingUser.userName }),
      t('users.form.twoFactor.reset'),
      t('users.form.twoFactor.reset'),
      t('common:actions.cancel')
    )
    if (!confirmed) return

    try {
      const response = await userService.resetTwoFactor(editingUser.id)
      if (response?.isSuccess === false) {
        setFormError(response.messages?.[0]?.message || t('users.form.errors.updateFailed'))
        return
      }
      setEditingUser(prev => ({ ...prev, twoFactorEnabled: false }))
      reportToTour('two-step sign-in reset')
    } catch (err) {
      setFormError(err.response?.data?.messages?.[0]?.message || t('common:errors.generic'))
    }
  }

  const toggleRole = (roleId) => {
    setFormData(prev => ({
      ...prev,
      roleIdList: prev.roleIdList.includes(roleId)
        ? prev.roleIdList.filter(id => id !== roleId)
        : [...prev.roleIdList, roleId]
    }))
  }

  const toggleNotification = (value) => {
    setFormData(prev => ({
      ...prev,
      allowedNotifications: prev.allowedNotifications.includes(value)
        ? prev.allowedNotifications.filter(v => v !== value)
        : [...prev.allowedNotifications, value]
    }))
  }

  // Externally managed users (OIDC/LDAP): identity, password and roles are owned by the provider, so those
  // inputs are locked here; only notification preferences remain editable.
  const editUserProvider = providerMeta(editingUser?.provider)
  const isExternalUser = !!editingUser && editUserProvider.external

  const totalPages = Math.ceil(totalCount / pageSize)

  const handlePageChange = (newPage) => {
    if (newPage >= 1 && newPage <= totalPages) {
      setCurrentPage(newPage)
    }
  }

  if (loading) return <SkeletonTable rows={pageSize} columns={5} />
  if (error) return <div className="error">{error}</div>

  return (
    <div className="page user-list-page">
      <Modal {...modalProps} />

      <PageHeader icon="group" title={t('users.title')} count={totalCount}>
        <button className="create-btn" onClick={handleCreate} data-tour="users.new">
          <Icon name="person_add" size={18} />
          <span>{t('users.create')}</span>
        </button>
      </PageHeader>

      {(users.length > 0 || searchTerm) && (
        <ListToolbar>
          <ListSearch value={searchTerm} onChange={setSearchTerm} placeholder={t('users.searchPlaceholder')} />
        </ListToolbar>
      )}

      {users.length === 0 ? (
        <div className="empty-state-card">
          <div className="empty-icon">
            <Icon name="group" size={64} />
          </div>
          <h3>{t('users.empty.title')}</h3>
          <p>{searchTerm ? t('users.empty.noMatch') : t('users.empty.getStarted')}</p>
          {!searchTerm && (
            <button className="empty-action-btn" onClick={handleCreate}>{t('users.empty.createFirst')}</button>
          )}
        </div>
      ) : (
        <div className="mv-table-card">
          <div className="mv-table-scroll">
            <table className="mv-table">
              <thead>
                <tr>
                  <th>{t('users.columns.user')}</th>
                  <th>{t('common:fields.email')}</th>
                  <th className="mv-col-tight">{t('common:fields.id')}</th>
                  <th className="mv-table-actions">{t('common:fields.actions')}</th>
                </tr>
              </thead>
              <tbody>
                {users.map(user => (
                  <tr key={user.id} className="mv-table-row is-clickable" onClick={() => handleEdit(user)}>
                    <td>
                      {/* Real name under the username: it identifies the same person, so
                          it does not need a column of its own. */}
                      <span className="mv-table-primary">{user.userName}</span>
                      <span className="mv-table-muted">
                        {[user.name, user.surname].filter(Boolean).join(' ') || t('users.noNameSet')}
                      </span>
                    </td>
                    <td>{user.email || <span className="mv-table-dim">—</span>}</td>
                    <td className="mv-col-tight">
                      <code className="mv-table-code">{user.id}</code>
                    </td>
                    <td className="mv-table-actions">
                      <TableActions>
                        <ActionButton intent="edit" icon="edit" title={t('common:actions.edit')} onClick={() => handleEdit(user)} />
                        <ActionButton intent="danger" icon="delete" title={t('common:actions.delete')} onClick={() => handleDelete(user.id)} />
                      </TableActions>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>

          <TableFooter totalCount={totalCount} noun={t('users.noun', { count: totalCount })}>
            <Pagination
              page={currentPage}
              pageSize={pageSize}
              totalCount={totalCount}
              onPageChange={handlePageChange}
              onPageSizeChange={(size) => { setPageSize(size); setCurrentPage(1) }}
            />
          </TableFooter>
        </div>
      )}

      {/* Create/Edit Modal */}
      {showFormModal && (
        <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) setShowFormModal(false) }}>
          <div className="form-modal" role="dialog" aria-modal="true" aria-label={editingUser ? t('users.form.editTitle') : t('users.form.createTitle')}>
            <div className="form-modal-header">
              <h2>{editingUser ? t('users.form.editTitle') : t('users.form.createTitle')}</h2>
              <button className="modal-close-btn" onClick={() => setShowFormModal(false)} aria-label={t('common:actions.close')}>
                <Icon name="close" size={20} />
              </button>
            </div>

            <div className="form-modal-body" data-tour-scope="users.form">
              {formError && <div className="form-error" role="alert"><Icon name="error" size={16} /><span>{formError}</span></div>}

              {isExternalUser && (
                <div className="form-error" style={{ background: 'transparent', color: 'var(--text-muted, #888)' }}>
                  <Icon name="info" size={16} />
                  <span>{t('users.form.externalNotice', { provider: editUserProvider.label })}</span>
                </div>
              )}

              {isExternalUser && (
                <div className="form-group">
                  <label className="role-item">
                    <input
                      type="checkbox"
                      checked={!!formData.lockout}
                      onChange={(e) => setFormData(prev => ({ ...prev, lockout: e.target.checked }))}
                    />
                    <Icon name="lock" size={14} />
                    <span>{t('users.form.locked')}</span>
                  </label>
                </div>
              )}

              {!editingUser && (
                <>
                  <div className="form-group">
                    <label htmlFor="userName">{t('users.form.userName')} *</label>
                    <input
                      id="userName"
                      type="text"
                      value={formData.userName}
                      onChange={(e) => setFormData(prev => ({ ...prev, userName: e.target.value }))}
                      placeholder={t('users.form.userNamePlaceholder')}
                      className="form-input"
                    />
                  </div>
                  <div className="form-group">
                    <label htmlFor="email">{t('common:fields.email')}</label>
                    <input
                      id="email"
                      type="email"
                      value={formData.email}
                      onChange={(e) => setFormData(prev => ({ ...prev, email: e.target.value }))}
                      placeholder={t('users.form.emailPlaceholder')}
                      className="form-input"
                    />
                  </div>
                </>
              )}

              <div className="form-row">
                <div className="form-group">
                  <label htmlFor="name">{t('users.form.name')}</label>
                  <input
                    id="name"
                    type="text"
                    value={formData.name}
                    onChange={(e) => setFormData(prev => ({ ...prev, name: e.target.value }))}
                    placeholder={t('users.form.namePlaceholder')}
                    className="form-input"
                    disabled={isExternalUser}
                  />
                </div>
                <div className="form-group">
                  <label htmlFor="surname">{t('users.form.surname')}</label>
                  <input
                    id="surname"
                    type="text"
                    value={formData.surname}
                    onChange={(e) => setFormData(prev => ({ ...prev, surname: e.target.value }))}
                    placeholder={t('users.form.surnamePlaceholder')}
                    className="form-input"
                    disabled={isExternalUser}
                  />
                </div>
              </div>

              <div className="form-group">
                <label htmlFor="password">{editingUser ? t('users.form.newPassword') : `${t('common:fields.password')} *`}</label>
                <input
                  id="password"
                  type="password"
                  value={formData.password}
                  onChange={(e) => setFormData(prev => ({ ...prev, password: e.target.value }))}
                  placeholder={editingUser ? t('users.form.keepPassword') : t('users.form.passwordPlaceholder')}
                  className="form-input"
                  disabled={isExternalUser}
                />
              </div>

              {editingUser?.twoFactorEnabled && (
                <div className="form-group">
                  <label><InfoTip text={t('users.form.twoFactor.hint')} /> {t('users.form.twoFactor.label')}</label>
                  <button type="button" className="btn btn-secondary" data-tour="users.reset-two-factor" onClick={handleResetTwoFactor}>
                    <Icon name="lock_reset" size={16} />
                    {t('users.form.twoFactor.reset')}
                  </button>
                </div>
              )}

              {(formData.password || !editingUser) && (
                <div className="form-group">
                  <label htmlFor="confirmPassword">{editingUser ? t('users.form.confirmNewPassword') : `${t('users.form.confirmPassword')} *`}</label>
                  <input
                    id="confirmPassword"
                    type="password"
                    value={formData.confirmPassword}
                    onChange={(e) => setFormData(prev => ({ ...prev, confirmPassword: e.target.value }))}
                    placeholder={t('users.form.confirmPasswordPlaceholder')}
                    className={`form-input${formData.confirmPassword && formData.password !== formData.confirmPassword ? ' input-error' : ''}`}
                  />
                  {formData.confirmPassword && formData.password !== formData.confirmPassword && (
                    <span className="field-error">{t('users.form.errors.passwordMismatch')}</span>
                  )}
                </div>
              )}

              <div className="form-group">
                <label>
                  {t('users.form.roles')}
                  <span className="selected-count">{t('users.form.selectedCount', { count: formData.roleIdList.length })}</span>
                </label>

                {rolesLoading ? (
                  <div className="roles-loading">{t('users.form.loadingRoles')}</div>
                ) : (
                  <div className="roles-list">
                    {/* Project roles are given through the members of a project, not here. */}
                    {allRoles.filter(role => role.scope !== 1 || formData.roleIdList.includes(role.id)).map(role => (
                      <label key={role.id} className="role-item">
                        <input
                          type="checkbox"
                          checked={formData.roleIdList.includes(role.id)}
                          onChange={() => toggleRole(role.id)}
                          disabled={isExternalUser}
                        />
                        <Icon name="shield" size={14} />
                        <span>{role.name}</span>
                      </label>
                    ))}
                    {allRoles.length === 0 && <div className="no-roles">{t('users.form.noRoles')}</div>}
                  </div>
                )}
              </div>

              <div className="form-group">
                <label>
                  {t('users.form.notifications')}
                  <span className="selected-count">{t('users.form.selectedCount', { count: formData.allowedNotifications.length })}</span>
                </label>
                <p style={{ fontSize: '12px', color: 'var(--text-muted, #888)', margin: '0 0 8px' }}>
                  {t('users.form.notificationsHint')}
                </p>

                <div className="roles-list">
                  {NOTIFICATION_OPTIONS.map(opt => {
                    // When "All" is picked, the specific types are implied - show them checked and locked.
                    const covered = opt.value !== 0 && formData.allowedNotifications.includes(0)
                    return (
                      <label key={opt.value} className="role-item">
                        <input
                          type="checkbox"
                          checked={covered || formData.allowedNotifications.includes(opt.value)}
                          disabled={covered}
                          onChange={() => toggleNotification(opt.value)}
                        />
                        <Icon name="notifications" size={14} />
                        <span>{opt.value === 0 ? t('common:values.all') : humanizeNotification(opt.name)}</span>
                      </label>
                    )
                  })}
                </div>
              </div>

              {editingUser?.auditInfo && (
                <AuditInfoCard auditInfo={editingUser.auditInfo} inline />
              )}
            </div>

            <div className="form-modal-footer">
              <button className="btn-cancel" onClick={() => setShowFormModal(false)}>{t('common:actions.cancel')}</button>
              <button className="btn-submit" onClick={handleFormSubmit} data-tour="users.save" disabled={formLoading}>
                {formLoading ? t('common:state.saving') : (editingUser ? t('users.form.update') : t('users.create'))}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  )
}

export default UserList
