import { useState, useEffect, useCallback, useRef } from 'react'
import { useTranslation } from 'react-i18next'
import { t as translate } from '../../i18n'
import roleService from '../../services/roleService'
import permissionService from '../../services/permissionService'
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
import './RoleList.css'
import Select from '../../components/Select'
import { ROLE_SCOPES, isProjectPermissionGroup } from '../../utils/permissionScopes'
import { PageHeader } from '../Settings/SettingsHubParts'

// Maps the ExternalProvider enum (number or name) to a label and whether the role is externally managed.
function providerMeta(p) {
  const map = {
    0: 'local', Local: 'local',
    1: 'oidc', Oidc: 'oidc',
    2: 'ldap', Ldap: 'ldap'
  }
  const kind = map[p] ?? 'local'
  return { label: translate(`users:providers.${kind}`), external: kind !== 'local' }
}

function RoleList() {
  const { t } = useTranslation('users')
  const [roles, setRoles] = useState([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const [searchTerm, setSearchTerm] = useState('')
  const [debouncedSearchTerm, setDebouncedSearchTerm] = useState('')
  const [currentPage, setCurrentPage] = useState(1)
  const [pageSize, setPageSize] = useState(20)
  const [totalCount, setTotalCount] = useState(0)

  // Form state
  const [showFormModal, setShowFormModal] = useState(false)
  const [editingRole, setEditingRole] = useState(null)
  const [formData, setFormData] = useState({ name: '', permissionIdList: [], scope: ROLE_SCOPES.instance })
  const [formLoading, setFormLoading] = useState(false)
  const [formError, setFormError] = useState('')

  // Permissions
  const [allPermissions, setAllPermissions] = useState([])
  const [permissionsLoading, setPermissionsLoading] = useState(false)
  const [permissionSearch, setPermissionSearch] = useState('')

  const { modalProps, showConfirm, showSuccess, showError } = useModal()

  useEffect(() => {
    const timer = setTimeout(() => {
      setDebouncedSearchTerm(searchTerm)
      setCurrentPage(1)
    }, 500)
    return () => clearTimeout(timer)
  }, [searchTerm])

  const loadRoles = useCallback(async (showLoading = false) => {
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
              filterBy: 'Name',
              value: debouncedSearchTerm,
              type: 1 // Contains
            }
          ]
        }
      }

      const response = await roleService.getAll(requestBody)
      const data = response?.data?.data || response?.data || []
      const total = response?.data?.totalDataCount || response?.totalDataCount || 0

      setRoles(data)
      setTotalCount(total)
    } catch (err) {
      setError(getApiErrorMessage(err, translate('users:roles.loadFailed')))
      console.error(err)
    } finally {
      if (showLoading) setLoading(false)
    }
  }, [currentPage, pageSize, debouncedSearchTerm])

  // Only the first load swaps the page for a skeleton; a search or page change refreshes in
  // place so the search box keeps its focus while typing.
  const loadedOnce = useRef(false)
  useEffect(() => {
    loadRoles(!loadedOnce.current)
    loadedOnce.current = true
  }, [loadRoles])

  const loadPermissions = async () => {
    if (allPermissions.length > 0) return
    setPermissionsLoading(true)
    try {
      const response = await permissionService.getAll()
      const data = response?.data?.data || response?.data || []
      setAllPermissions(data)
    } catch (err) {
      console.error('Failed to load permissions', err)
    } finally {
      setPermissionsLoading(false)
    }
  }

  const handleCreate = async () => {
    await loadPermissions()
    setEditingRole(null)
    setFormData({ name: '', permissionIdList: [], scope: ROLE_SCOPES.instance })
    setFormError('')
    setPermissionSearch('')
    setShowFormModal(true)
  }

  const handleEdit = async (role) => {
    await loadPermissions()
    setFormError('')
    setPermissionSearch('')

    try {
      const response = await roleService.getById(role.id)
      const detail = response?.data || response

      setEditingRole(detail)
      setFormData({
        name: detail.name || '',
        permissionIdList: detail.permissions?.map(p => p.id) || [],
        scope: detail.scope ?? ROLE_SCOPES.instance
      })
      setShowFormModal(true)
    } catch (err) {
      await showError(t('roles.loadDetailFailed'))
      console.error(err)
    }
  }

  const handleDelete = async (id) => {
    const confirmed = await showConfirm(
      t('roles.delete.confirm'),
      t('roles.delete.title'),
      t('common:actions.delete'),
      t('common:actions.cancel')
    )
    if (!confirmed) return

    try {
      const response = await roleService.delete(id)
      if (response?.isSuccess === false) {
        const message = response.messages?.[0]?.message || t('roles.delete.failed')
        await showError(message)
        return
      }
      reportToTour('role deleted')
      await loadRoles(true)
      await showSuccess(t('roles.delete.success'))
    } catch (err) {
      await showError(t('roles.delete.failedRetry'))
      console.error(err)
    }
  }

  const handleFormSubmit = async () => {
    if (!formData.name.trim()) {
      setFormError(t('roles.form.errors.nameRequired'))
      return
    }

    setFormLoading(true)
    setFormError('')

    try {
      if (editingRole) {
        const response = await roleService.update(editingRole.id, {
          name: formData.name,
          permissionIdList: formData.permissionIdList
        })
        if (response?.isSuccess === false) {
          setFormError(response.messages?.[0]?.message || t('roles.form.errors.updateFailed'))
          setFormLoading(false)
          return
        }
        setShowFormModal(false)
        setFormLoading(false)
        reportToTour('role saved')
        loadRoles(true)
        await showSuccess(t('roles.form.updated'))
      } else {
        const response = await roleService.create({
          name: formData.name,
          scope: formData.scope,
          permissionIdList: formData.permissionIdList
        })
        if (response?.isSuccess === false) {
          setFormError(response.messages?.[0]?.message || t('roles.form.errors.createFailed'))
          setFormLoading(false)
          return
        }
        setShowFormModal(false)
        setFormLoading(false)
        reportToTour('role saved')
        loadRoles(true)
        await showSuccess(t('roles.form.created'))
      }
    } catch (err) {
      setFormError(err.response?.data?.messages?.[0]?.message || t('common:errors.generic'))
      setFormLoading(false)
      console.error(err)
    }
  }

  const togglePermission = (permId) => {
    setFormData(prev => ({
      ...prev,
      permissionIdList: prev.permissionIdList.includes(permId)
        ? prev.permissionIdList.filter(id => id !== permId)
        : [...prev.permissionIdList, permId]
    }))
  }

  const toggleGroupPermissions = (groupPermissions) => {
    const groupIds = groupPermissions.map(p => p.id)
    const allSelected = groupIds.every(id => formData.permissionIdList.includes(id))

    setFormData(prev => ({
      ...prev,
      permissionIdList: allSelected
        ? prev.permissionIdList.filter(id => !groupIds.includes(id))
        : [...new Set([...prev.permissionIdList, ...groupIds])]
    }))
  }

  const groupedPermissions = allPermissions.reduce((acc, perm) => {
    const group = perm.permissionGroup || 'Other'
    if (!acc[group]) acc[group] = { description: perm.permissionGroupDescription, permissions: [] }
    acc[group].permissions.push(perm)
    return acc
  }, {})

  const filteredGroups = Object.entries(groupedPermissions).filter(([groupName, group]) => {
    // A project role holds project permissions only.
    if (formData.scope === ROLE_SCOPES.project && !isProjectPermissionGroup(groupName)) return false
    if (!permissionSearch) return true
    const search = permissionSearch.toLowerCase()
    return groupName.toLowerCase().includes(search) ||
      (group.description || '').toLowerCase().includes(search) ||
      group.permissions.some(p => p.name.toLowerCase().includes(search))
  })

  // Externally managed roles (OIDC/LDAP) mirror a provider group: the name is owned there, so it is locked
  // here; only the permission set is editable.
  const roleProvider = providerMeta(editingRole?.provider)
  const isExternalRole = !!editingRole && roleProvider.external

  const totalPages = Math.ceil(totalCount / pageSize)

  const handlePageChange = (newPage) => {
    if (newPage >= 1 && newPage <= totalPages) {
      setCurrentPage(newPage)
    }
  }

  if (loading) return <SkeletonTable rows={pageSize} columns={3} />
  if (error) return <div className="error">{error}</div>

  return (
    <div className="page role-list">
      <Modal {...modalProps} />

      <PageHeader icon="shield" title={t('roles.title')} count={totalCount}>
        <button className="create-btn" onClick={handleCreate} data-tour="roles.new">
          <Icon name="add" size={18} />
          <span>{t('roles.create')}</span>
        </button>
      </PageHeader>

      {(roles.length > 0 || searchTerm) && (
        <ListToolbar>
          <ListSearch value={searchTerm} onChange={setSearchTerm} placeholder={t('roles.searchPlaceholder')} />
        </ListToolbar>
      )}

      {roles.length === 0 ? (
        <div className="empty-state-card">
          <div className="empty-icon">
            <Icon name="shield" size={64} />
          </div>
          <h3>{t('roles.empty.title')}</h3>
          <p>{searchTerm ? t('roles.empty.noMatch') : t('roles.empty.getStarted')}</p>
          {!searchTerm && (
            <button className="empty-action-btn" onClick={handleCreate}>{t('roles.empty.createFirst')}</button>
          )}
        </div>
      ) : (
        <div className="mv-table-card">
          <div className="mv-table-scroll">
            <table className="mv-table">
              <thead>
                <tr>
                  <th>{t('roles.columns.role')}</th>
                  <th>{t('roles.columns.scope')}</th>
                  <th className="mv-col-tight">{t('common:fields.id')}</th>
                  <th className="mv-table-actions">{t('common:fields.actions')}</th>
                </tr>
              </thead>
              <tbody>
                {roles.map(role => (
                  <tr key={role.id} className="mv-table-row is-clickable" onClick={() => handleEdit(role)}>
                    <td>
                      <span className="mv-table-primary">{role.name}</span>
                    </td>
                    <td>
                      <span className={`role-scope-chip${role.scope === ROLE_SCOPES.project ? ' is-project' : ''}`}>
                        {role.scope === ROLE_SCOPES.project ? t('roles.scopes.project') : t('roles.scopes.instance')}
                      </span>
                    </td>
                    <td className="mv-col-tight">
                      <code className="mv-table-code">{role.id}</code>
                    </td>
                    <td className="mv-table-actions">
                      <TableActions>
                        <ActionButton intent="edit" icon="edit" title={t('common:actions.edit')} onClick={() => handleEdit(role)} />
                        <ActionButton intent="danger" icon="delete" title={t('common:actions.delete')} onClick={() => handleDelete(role.id)} />
                      </TableActions>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>

          <TableFooter totalCount={totalCount} noun={t('roles.noun', { count: totalCount })}>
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
          <div className="form-modal" role="dialog" aria-modal="true" aria-label={editingRole ? t('roles.form.editTitle') : t('roles.form.createTitle')}>
            <div className="form-modal-header">
              <h2>{editingRole ? t('roles.form.editTitle') : t('roles.form.createTitle')}</h2>
              <button className="modal-close-btn" onClick={() => setShowFormModal(false)} aria-label={t('common:actions.close')}>
                <Icon name="close" size={20} />
              </button>
            </div>

            <div className="form-modal-body" data-tour-scope="roles.form">
              {formError && <div className="form-error" role="alert"><Icon name="error" size={16} /><span>{formError}</span></div>}

              {isExternalRole && (
                <div className="form-error" style={{ background: 'transparent', color: 'var(--text-muted, #888)' }}>
                  <Icon name="info" size={16} />
                  <span>{t('roles.form.externalNotice', { provider: roleProvider.label })}</span>
                </div>
              )}

              <div className="form-group">
                <label htmlFor="roleName">{t('roles.form.name')} *</label>
                <input
                  id="roleName"
                  type="text"
                  value={formData.name}
                  onChange={(e) => setFormData(prev => ({ ...prev, name: e.target.value }))}
                  placeholder={t('roles.form.namePlaceholder')}
                  className="form-input"
                  disabled={isExternalRole}
                />
              </div>

              <div className="form-group">
                <label htmlFor="roleScope">
                  <InfoTip
                    text={(formData.scope === ROLE_SCOPES.project
                      ? t('roles.form.scopeProjectHint')
                      : t('roles.form.scopeInstanceHint'))
                      + (editingRole ? ` ${t('roles.form.scopeLocked')}` : '')}
                  />
                  {t('roles.columns.scope')}
                </label>
                <Select
                  id="roleScope"
                  className="form-input"
                  value={String(formData.scope)}
                  disabled={!!editingRole}
                  onChange={(e) => {
                    const scope = Number(e.target.value)
                    const projectIds = new Set(Object.entries(groupedPermissions).filter(([name]) => isProjectPermissionGroup(name)).flatMap(([, group]) => group.permissions.map(p => p.id)))
                    setFormData(prev => ({ ...prev, scope, permissionIdList: scope === ROLE_SCOPES.project ? prev.permissionIdList.filter(id => projectIds.has(id)) : prev.permissionIdList }))
                  }}
                >
                  <option value={ROLE_SCOPES.instance}>{t('roles.form.scopeInstance')}</option>
                  <option value={ROLE_SCOPES.project}>{t('roles.form.scopeProject')}</option>
                </Select>
              </div>

              <div className="form-group">
                <label>
                  {t('roles.form.permissions')}
                  <span className="selected-count">{t('users.form.selectedCount', { count: formData.permissionIdList.length })}</span>
                </label>

                {permissionsLoading ? (
                  <div className="permissions-loading">{t('roles.form.loadingPermissions')}</div>
                ) : (
                  <>
                    <div className="permission-search">
                      <input
                        type="text"
                        value={permissionSearch}
                        onChange={(e) => setPermissionSearch(e.target.value)}
                        placeholder={t('roles.form.searchPermissions')}
                        className="form-input"
                      />
                    </div>
                    <div className="permissions-list">
                      {filteredGroups.map(([groupName, group]) => {
                        const groupIds = group.permissions.map(p => p.id)
                        const allSelected = groupIds.every(id => formData.permissionIdList.includes(id))
                        const someSelected = groupIds.some(id => formData.permissionIdList.includes(id))

                        return (
                          <div key={groupName} className="permission-group">
                            <div className="permission-group-header" onClick={() => toggleGroupPermissions(group.permissions)}>
                              <input
                                type="checkbox"
                                checked={allSelected}
                                ref={(el) => { if (el) el.indeterminate = someSelected && !allSelected }}
                                onChange={() => toggleGroupPermissions(group.permissions)}
                              />
                              {group.description && <span className="group-description">{group.description}</span>}
                            </div>
                            <div className="permission-items">
                              {group.permissions.map(perm => (
                                <label key={perm.id} className="permission-item">
                                  <input
                                    type="checkbox"
                                    checked={formData.permissionIdList.includes(perm.id)}
                                    onChange={() => togglePermission(perm.id)}
                                  />
                                  <span className="perm-name">{perm.name}</span>
                                  {perm.description && <span className="perm-description">{perm.description}</span>}
                                </label>
                              ))}
                            </div>
                          </div>
                        )
                      })}
                      {filteredGroups.length === 0 && (
                        <div className="no-permissions">{t('roles.form.noPermissions')}</div>
                      )}
                    </div>
                  </>
                )}
              </div>

              {editingRole?.auditInfo && (
                <AuditInfoCard auditInfo={editingRole.auditInfo} inline />
              )}
            </div>

            <div className="form-modal-footer">
              <button className="btn-cancel" onClick={() => setShowFormModal(false)}>{t('common:actions.cancel')}</button>
              <button className="btn-submit" onClick={handleFormSubmit} data-tour="roles.save" disabled={formLoading}>
                {formLoading ? t('common:state.saving') : (editingRole ? t('roles.form.update') : t('roles.create'))}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  )
}

export default RoleList
