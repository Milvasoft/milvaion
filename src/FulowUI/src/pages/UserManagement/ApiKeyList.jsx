import { useState, useEffect, useCallback, useRef } from 'react'
import { useTranslation } from 'react-i18next'
import { t as translate } from '../../i18n'
import apiKeyService from '../../services/apiKeyService'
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
import { TableFooter, TimeCell, StatusCell } from '../../components/TableParts'
import { ListToolbar, ListSearch } from '../../components/ListPage'

const isSuperAdminPermission = (p) => p?.permissionGroup === 'App' && p?.name === 'SuperAdmin'
// RoleList.css carries the shared list-page styling (header, table, pagination, form modal), all scoped under
// .role-list. This page reuses that class alongside its own so the two screens cannot drift apart visually.
// ApiKeyList.css only adds what is specific to api keys.
import './RoleList.css'
import './ApiKeyList.css'
import Select from '../../components/Select'
import { PageHeader } from '../Settings/SettingsHubParts'
import { useProjects } from '../../contexts/ProjectContext'
import { inProject } from '../../services/projectService'

// Built when the form renders, so the labels follow the chosen language.
const getExpiryOptions = () => [
  { label: translate('users:apiKeys.expiry.days', { count: 30 }), days: 30 },
  { label: translate('users:apiKeys.expiry.days', { count: 90 }), days: 90 },
  { label: translate('users:apiKeys.expiry.oneYear'), days: 365 },
  { label: translate('users:apiKeys.expiry.never'), days: null }
]

/* `tone` is the shared vocabulary from `table.css`: it colours the status label and the
   row's left edge together, so a dead key is visible before the column is read. */
const getStatus = (apiKey) => {
  if (apiKey.revokedAt) return { label: translate('users:apiKeys.status.revoked'), tone: 'danger', icon: 'block' }
  if (apiKey.expiresAt && new Date(apiKey.expiresAt) <= new Date()) {
    return { label: translate('users:apiKeys.status.expired'), tone: 'warning', icon: 'schedule' }
  }

  return { label: translate('common:values.active'), tone: 'success', icon: 'check_circle' }
}

function ApiKeyList() {
  const { t } = useTranslation('users')
  const [apiKeys, setApiKeys] = useState([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const [searchTerm, setSearchTerm] = useState('')
  const [debouncedSearchTerm, setDebouncedSearchTerm] = useState('')
  const [currentPage, setCurrentPage] = useState(1)
  const [pageSize, setPageSize] = useState(20)
  const [totalCount, setTotalCount] = useState(0)

  // Form state
  const [showFormModal, setShowFormModal] = useState(false)
  const [editingApiKey, setEditingApiKey] = useState(null)
  const [formData, setFormData] = useState({ name: '', description: '', expiryDays: 90, permissionIdList: [], project: null })
  const projectState = useProjects()
  // A key belongs to one project. It can be created in any project where the user may create keys.
  const keyProjects = projectState.enabled
    ? projectState.projects.filter(p => !p.isArchived && (p.permissions.includes('App.SuperAdmin') || p.permissions.includes('ApiKeyManagement.Create')))
    : []
  const [formLoading, setFormLoading] = useState(false)
  const [formError, setFormError] = useState('')

  // The generated key is returned exactly once, so it lives here until the user dismisses it.
  const [createdKey, setCreatedKey] = useState(null)
  const [keyCopied, setKeyCopied] = useState(false)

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

  const loadApiKeys = useCallback(async (showLoading = false) => {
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

      const response = await apiKeyService.getAll(requestBody)
      const data = response?.data?.data || response?.data || []
      const total = response?.data?.totalDataCount || response?.totalDataCount || 0

      setApiKeys(data)
      setTotalCount(total)
    } catch (err) {
      setError(getApiErrorMessage(err, translate('users:apiKeys.loadFailed')))
      console.error(err)
    } finally {
      if (showLoading) setLoading(false)
    }
  }, [currentPage, pageSize, debouncedSearchTerm])

  // Only the first load swaps the page for a skeleton; a search or page change refreshes in
  // place so the search box keeps its focus while typing.
  const loadedOnce = useRef(false)
  useEffect(() => {
    loadApiKeys(!loadedOnce.current)
    loadedOnce.current = true
  }, [loadApiKeys])

  const loadPermissions = async () => {
    if (allPermissions.length > 0) return allPermissions
    setPermissionsLoading(true)
    try {
      const response = await permissionService.getAll()
      const data = response?.data?.data || response?.data || []
      // The API never lets a key hold App.SuperAdmin, so offering it would only end in a 403.
      const grantable = data.filter(p => !isSuperAdminPermission(p))
      setAllPermissions(grantable)
      return grantable
    } catch (err) {
      console.error('Failed to load permissions', err)
      return null
    } finally {
      setPermissionsLoading(false)
    }
  }

  const handleCreate = async () => {
    await loadPermissions()
    setEditingApiKey(null)
    setFormData({ name: '', description: '', expiryDays: 90, permissionIdList: [], project: projectState.current?.slug ?? null })
    setFormError('')
    setPermissionSearch('')
    setShowFormModal(true)
  }

  const handleEdit = async (apiKey) => {
    const grantable = await loadPermissions()
    const grantableIds = grantable ? new Set(grantable.map(p => p.id)) : null
    setFormError('')
    setPermissionSearch('')

    try {
      const response = await apiKeyService.getById(apiKey.id)
      const detail = response?.data || response

      setEditingApiKey(detail)
      setFormData({
        name: detail.name || '',
        description: detail.description || '',
        expiryDays: null,
        // A key created before SuperAdmin was blocked may still carry it; drop it so the key can be saved.
        permissionIdList: detail.permissions?.map(p => p.id).filter(id => !grantableIds || grantableIds.has(id)) || []
      })
      setShowFormModal(true)
    } catch (err) {
      await showError(t('apiKeys.loadDetailFailed'))
      console.error(err)
    }
  }

  const handleRevoke = async (apiKey) => {
    const confirmed = await showConfirm(
      t('apiKeys.revoke.confirm', { name: apiKey.name }),
      t('apiKeys.revoke.title'),
      t('apiKeys.revoke.action'),
      t('common:actions.cancel')
    )
    if (!confirmed) return

    try {
      const response = await apiKeyService.revoke(apiKey.id)
      if (response?.isSuccess === false) {
        await showError(response.messages?.[0]?.message || t('apiKeys.revoke.failed'))
        return
      }
      reportToTour('API key revoked')
      await loadApiKeys(true)
      await showSuccess(t('apiKeys.revoke.success'))
    } catch (err) {
      await showError(t('apiKeys.revoke.failedRetry'))
      console.error(err)
    }
  }

  const handleDelete = async (id) => {
    const confirmed = await showConfirm(
      t('apiKeys.delete.confirm'),
      t('apiKeys.delete.title'),
      t('common:actions.delete'),
      t('common:actions.cancel')
    )
    if (!confirmed) return

    try {
      const response = await apiKeyService.delete(id)
      if (response?.isSuccess === false) {
        await showError(response.messages?.[0]?.message || t('apiKeys.delete.failed'))
        return
      }
      reportToTour('API key deleted')
      await loadApiKeys(true)
      await showSuccess(t('apiKeys.delete.success'))
    } catch (err) {
      await showError(t('apiKeys.delete.failedRetry'))
      console.error(err)
    }
  }

  const handleFormSubmit = async () => {
    if (!formData.name.trim()) {
      setFormError(t('apiKeys.form.errors.nameRequired'))
      return
    }

    setFormLoading(true)
    setFormError('')

    try {
      if (editingApiKey) {
        const response = await apiKeyService.update(editingApiKey.id, {
          name: formData.name,
          description: formData.description,
          permissionIdList: formData.permissionIdList
        })
        if (response?.isSuccess === false) {
          setFormError(response.messages?.[0]?.message || t('apiKeys.form.errors.updateFailed'))
          setFormLoading(false)
          return
        }
        setShowFormModal(false)
        setFormLoading(false)
        reportToTour('API key saved')
        loadApiKeys(true)
        await showSuccess(t('apiKeys.form.updated'))
      } else {
        const expiresAt = formData.expiryDays
          ? new Date(Date.now() + formData.expiryDays * 24 * 60 * 60 * 1000).toISOString()
          : null

        const otherProject = formData.project && formData.project !== projectState.current?.slug ? formData.project : null

        const response = await apiKeyService.create({
          name: formData.name,
          description: formData.description,
          expiresAt,
          permissionIdList: formData.permissionIdList
        }, otherProject ? inProject(otherProject) : undefined)

        if (response?.isSuccess === false) {
          setFormError(response.messages?.[0]?.message || t('apiKeys.form.errors.createFailed'))
          setFormLoading(false)
          return
        }

        const created = response?.data || response

        setShowFormModal(false)
        setFormLoading(false)
        setKeyCopied(false)
        reportToTour('API key created')
        setCreatedKey({ ...created, project: keyProjects.find(p => p.slug === (formData.project ?? projectState.current?.slug))?.name ?? null })
        loadApiKeys(true)
      }
    } catch (err) {
      setFormError(err.response?.data?.messages?.[0]?.message || t('common:errors.generic'))
      setFormLoading(false)
      console.error(err)
    }
  }

  const handleCopyKey = async () => {
    try {
      await navigator.clipboard.writeText(createdKey.key)
      setKeyCopied(true)
      setTimeout(() => setKeyCopied(false), 2000)
    } catch (err) {
      console.error('Failed to copy key', err)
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
    if (!permissionSearch) return true
    const search = permissionSearch.toLowerCase()
    return groupName.toLowerCase().includes(search) ||
      (group.description || '').toLowerCase().includes(search) ||
      group.permissions.some(p => p.name.toLowerCase().includes(search))
  })

  const totalPages = Math.ceil(totalCount / pageSize)

  const handlePageChange = (newPage) => {
    if (newPage >= 1 && newPage <= totalPages) {
      setCurrentPage(newPage)
    }
  }

  if (loading) return <SkeletonTable rows={pageSize} columns={6} />
  if (error) return <div className="error">{error}</div>

  return (
    <div className="page role-list api-key-list">
      <Modal {...modalProps} />

      <PageHeader icon="key" title={t('apiKeys.title')} count={totalCount}>
        <button className="create-btn" onClick={handleCreate} data-tour="api-keys.new">
          <Icon name="add" size={18} />
          <span>{t('apiKeys.create')}</span>
        </button>
      </PageHeader>

      {(apiKeys.length > 0 || searchTerm) && (
        <ListToolbar>
          <ListSearch value={searchTerm} onChange={setSearchTerm} placeholder={t('apiKeys.searchPlaceholder')} />
        </ListToolbar>
      )}

      {apiKeys.length === 0 ? (
        <div className="empty-state-card">
          <div className="empty-icon">
            <Icon name="key" size={64} />
          </div>
          <h3>{t('apiKeys.empty.title')}</h3>
          <p>
            {searchTerm
              ? t('apiKeys.empty.noMatch')
              : t('apiKeys.empty.getStarted')}
          </p>
          {!searchTerm && (
            <button className="empty-action-btn" onClick={handleCreate}>{t('apiKeys.empty.createFirst')}</button>
          )}
        </div>
      ) : (
        <div className="mv-table-card">
          <div className="mv-table-scroll">
            <table className="mv-table">
              <thead>
                <tr>
                  <th>{t('apiKeys.columns.key')}</th>
                  <th className="mv-col-tight">{t('common:fields.status')}</th>
                  <th className="mv-col-tight">{t('apiKeys.columns.expires')}</th>
                  <th className="mv-col-tight">{t('apiKeys.columns.lastUsed')}</th>
                  <th className="mv-table-actions">{t('common:fields.actions')}</th>
                </tr>
              </thead>
              <tbody>
                {apiKeys.map(apiKey => {
                  const status = getStatus(apiKey)

                  return (
                    <tr
                      key={apiKey.id}
                      className={'mv-table-row is-clickable' + (status.tone === 'success' ? '' : ` tone-${status.tone}`)}
                      onClick={() => handleEdit(apiKey)}
                    >
                      <td>
                        {/* The masked key belongs under the name - it identifies the same
                            key, and nobody scans a column of masked strings. */}
                        <span className="mv-table-primary">{apiKey.name}</span>
                        <span className="mv-table-muted">{apiKey.maskedKey || '—'}</span>
                      </td>
                      <td className="mv-col-tight">
                        <StatusCell status={status} />
                      </td>
                      <td className="mv-col-tight">
                        {apiKey.expiresAt
                          ? <TimeCell value={apiKey.expiresAt} />
                          : <span className="mv-table-dim">{t('common:state.never')}</span>}
                      </td>
                      <td className="mv-col-tight">
                        <TimeCell value={apiKey.lastUsedAt} placeholder={t('apiKeys.neverUsed')} />
                      </td>
                      <td className="mv-table-actions">
                        <TableActions>
                          <ActionButton intent="edit" icon="edit" title={t('common:actions.edit')} onClick={() => handleEdit(apiKey)} />
                          {!apiKey.revokedAt && (
                            <ActionButton intent="danger" icon="block" title={t('apiKeys.revoke.action')} data-tour="api-keys.revoke" onClick={() => handleRevoke(apiKey)} />
                          )}
                          <ActionButton intent="danger" icon="delete" title={t('common:actions.delete')} onClick={() => handleDelete(apiKey.id)} />
                        </TableActions>
                      </td>
                    </tr>
                  )
                })}
              </tbody>
            </table>
          </div>

          <TableFooter totalCount={totalCount} noun={t('apiKeys.noun', { count: totalCount })}>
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
          <div className="form-modal" role="dialog" aria-modal="true" aria-label={editingApiKey ? t('apiKeys.form.editTitle') : t('apiKeys.form.createTitle')}>
            <div className="form-modal-header">
              <h2>{editingApiKey ? t('apiKeys.form.editTitle') : t('apiKeys.form.createTitle')}</h2>
              <button className="modal-close-btn" onClick={() => setShowFormModal(false)} aria-label={t('common:actions.close')}>
                <Icon name="close" size={20} />
              </button>
            </div>

            <div className="form-modal-body" data-tour-scope="api-keys.form">
              {formError && <div className="form-error" role="alert"><Icon name="error" size={16} /><span>{formError}</span></div>}

              {!editingApiKey && keyProjects.length > 0 && (
                <div className="form-group">
                  <label htmlFor="apiKeyProject"><InfoTip text={t('apiKeys.form.projectHint')} />{t('apiKeys.form.project')}</label>
                  <Select
                    id="apiKeyProject"
                    className="form-input"
                    value={formData.project ?? ''}
                    onChange={(e) => setFormData(prev => ({ ...prev, project: e.target.value }))}
                    disabled={keyProjects.length < 2}
                  >
                    {keyProjects.map(p => <option key={p.slug} value={p.slug}>{p.name}</option>)}
                  </Select>
                </div>
              )}
              {editingApiKey && projectState.enabled && (
                <div className="form-group">
                  <span className="form-label">{t('apiKeys.form.project')}</span>
                  <span className="field-hint">{t('apiKeys.form.projectFixed', { project: projectState.current?.name })}</span>
                </div>
              )}

              <div className="form-group">
                <label htmlFor="apiKeyName">{t('common:fields.name')} *</label>
                <input
                  id="apiKeyName"
                  type="text"
                  value={formData.name}
                  onChange={(e) => setFormData(prev => ({ ...prev, name: e.target.value }))}
                  placeholder={t('apiKeys.form.namePlaceholder')}
                  className="form-input"
                />
              </div>

              <div className="form-group">
                <label htmlFor="apiKeyDescription">{t('common:fields.description')}</label>
                <input
                  id="apiKeyDescription"
                  type="text"
                  value={formData.description}
                  onChange={(e) => setFormData(prev => ({ ...prev, description: e.target.value }))}
                  placeholder={t('apiKeys.form.descriptionPlaceholder')}
                  className="form-input"
                />
              </div>

              {!editingApiKey && (
                <div className="form-group">
                  <label htmlFor="apiKeyExpiry"><InfoTip text={t('apiKeys.form.expiryHint')} />{t('apiKeys.columns.expires')}</label>
                  <Select
                    id="apiKeyExpiry"
                    className="form-input"
                    value={formData.expiryDays === null ? 'never' : formData.expiryDays}
                    onChange={(e) => setFormData(prev => ({
                      ...prev,
                      expiryDays: e.target.value === 'never' ? null : Number(e.target.value)
                    }))}
                  >
                    {getExpiryOptions().map(option => (
                      <option key={option.days ?? 'never'} value={option.days === null ? 'never' : option.days}>
                        {option.label}
                      </option>
                    ))}
                  </Select>
                </div>
              )}

              <div className="form-group">
                <label>
                  <InfoTip text={t('apiKeys.form.permissionsHint')} />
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

              {editingApiKey?.auditInfo && (
                <AuditInfoCard auditInfo={editingApiKey.auditInfo} inline />
              )}
            </div>

            <div className="form-modal-footer">
              <button className="btn-cancel" onClick={() => setShowFormModal(false)}>{t('common:actions.cancel')}</button>
              <button className="btn-submit" onClick={handleFormSubmit} data-tour="api-keys.save" disabled={formLoading}>
                {formLoading ? t('common:state.saving') : (editingApiKey ? t('apiKeys.form.update') : t('apiKeys.create'))}
              </button>
            </div>
          </div>
        </div>
      )}

      {/* Generated key reveal - shown once, never again */}
      {createdKey && (
        <div className="modal-overlay">
          <div className="form-modal key-reveal-modal" role="dialog" aria-modal="true" aria-label={t('apiKeys.reveal.title')}>
            <div className="form-modal-header">
              <h2>{t('apiKeys.reveal.title')}</h2>
            </div>

            <div className="form-modal-body">
              <div className="key-reveal-warning">
                <Icon name="warning" size={18} />
                <span>{t('apiKeys.reveal.warning')}</span>
              </div>

              <div className="form-group">
                <label>{createdKey.project ? t('apiKeys.reveal.nameInProject', { name: createdKey.name, project: createdKey.project }) : createdKey.name}</label>
                <div className="key-reveal-box">
                  <code>{createdKey.key}</code>
                  <button className="key-copy-btn" data-tour="api-keys.copy" onClick={handleCopyKey} title={t('common:actions.copyToClipboard')}>
                    <Icon name={keyCopied ? 'check' : 'content_copy'} size={16} />
                    <span>{keyCopied ? t('common:actions.copied') : t('common:actions.copy')}</span>
                  </button>
                </div>
              </div>

              <div className="form-group">
                <label>{t('apiKeys.reveal.howTo')}</label>
                <pre className="key-usage-snippet">{`X-ApiKey: ${createdKey.key.slice(0, 12)}...`}</pre>
                <span className="field-hint">{t('apiKeys.reveal.howToHint')}</span>
              </div>
            </div>

            <div className="form-modal-footer">
              <button className="btn-submit" onClick={() => { setCreatedKey(null); setKeyCopied(false) }}>
                {t('apiKeys.reveal.done')}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  )
}

export default ApiKeyList
