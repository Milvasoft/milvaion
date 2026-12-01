import { useState, useEffect, useCallback } from 'react'
import secretService from '../../services/secretService'
import Icon from '../../components/Icon'
import Modal from '../../components/Modal'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import AuditInfoCard from '../../components/AuditInfoCard'
import TableActions, { ActionButton } from '../../components/TableActions'
import { TableToolbar, TableSearch, TableFooter } from '../../components/TableParts'
// Shared list-page styling (header, table, form modal) lives in RoleList.css, scoped under .role-list.
import '../UserManagement/RoleList.css'
import './SecretList.css'

const NAME_PATTERN = /^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$/

const emptyForm = () => ({ name: '', description: '', value: '' })

const referenceFor = (name) => `{{secret:${name}}}`

// navigator.clipboard needs a secure origin; the dashboard often runs over plain HTTP on a local network.
const copyText = async (text) => {
  if (navigator.clipboard?.writeText) {
    await navigator.clipboard.writeText(text)
    return
  }
  const field = document.createElement('textarea')
  field.value = text
  field.setAttribute('readonly', '')
  field.style.position = 'fixed'
  field.style.opacity = '0'
  document.body.appendChild(field)
  field.select()
  document.execCommand('copy')
  document.body.removeChild(field)
}

function SecretList() {
  const [secrets, setSecrets] = useState([])
  const [settings, setSettings] = useState(null)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const [searchTerm, setSearchTerm] = useState('')
  const [debouncedSearchTerm, setDebouncedSearchTerm] = useState('')
  const [copied, setCopied] = useState(null)

  const [showFormModal, setShowFormModal] = useState(false)
  const [editing, setEditing] = useState(null)
  const [formData, setFormData] = useState(emptyForm())
  const [showValue, setShowValue] = useState(false)
  const [formLoading, setFormLoading] = useState(false)
  const [formError, setFormError] = useState('')

  const { modalProps, showConfirm, showSuccess, showError } = useModal()

  useEffect(() => {
    const timer = setTimeout(() => setDebouncedSearchTerm(searchTerm), 400)
    return () => clearTimeout(timer)
  }, [searchTerm])

  useEffect(() => {
    secretService.getSettings()
      .then(response => setSettings(response?.data || response))
      .catch(() => setSettings(null))
  }, [])

  const loadSecrets = useCallback(async (showLoading = false) => {
    try {
      if (showLoading) setLoading(true)
      setError(null)

      const response = await secretService.getAll(debouncedSearchTerm ? { searchTerm: debouncedSearchTerm } : {})
      setSecrets(response?.data?.data || response?.data || [])
    } catch (err) {
      setError(getApiErrorMessage(err, 'Failed to load secrets'))
    } finally {
      if (showLoading) setLoading(false)
    }
  }, [debouncedSearchTerm])

  useEffect(() => {
    loadSecrets(true)
  }, [loadSecrets])

  const encryptionReady = settings?.encryptionConfigured === true

  const closeForm = () => {
    // Drop the typed value as soon as the form closes.
    setFormData(emptyForm())
    setShowValue(false)
    setShowFormModal(false)
  }

  const openCreate = () => {
    setEditing(null)
    setFormData(emptyForm())
    setShowValue(false)
    setFormError('')
    setShowFormModal(true)
  }

  const openEdit = (secret) => {
    setEditing(secret)
    setFormData({ name: secret.name, description: secret.description || '', value: '' })
    setShowValue(false)
    setFormError('')
    setShowFormModal(true)
  }

  const handleCopy = async (event, text) => {
    event.stopPropagation()
    try {
      await copyText(text)
      setCopied(text)
      setTimeout(() => setCopied(null), 1600)
    } catch (err) {
      console.error('Copy failed:', err)
    }
  }

  const handleDelete = async (secret) => {
    const confirmed = await showConfirm(
      `"${secret.name}" will be deleted permanently. Jobs that still use ${referenceFor(secret.name)} will fail when they run.`,
      'Delete Secret',
      'Delete',
      'Cancel'
    )
    if (!confirmed) return

    try {
      const response = await secretService.delete(secret.id)
      if (response?.isSuccess === false) {
        await showError(response.messages?.[0]?.message || 'Failed to delete the secret.')
        return
      }
      await loadSecrets(true)
      await showSuccess('Secret deleted')
    } catch (err) {
      await showError(getApiErrorMessage(err, 'Failed to delete the secret.'))
    }
  }

  const handleSubmit = async () => {
    if (!editing) {
      if (!NAME_PATTERN.test(formData.name.trim())) {
        setFormError("Name may contain letters, digits, '.', '-' and '_' and must start with a letter or digit.")
        return
      }
      if (!formData.value) {
        setFormError('Value is required.')
        return
      }
    }

    setFormLoading(true)
    setFormError('')

    try {
      const response = editing
        ? await secretService.update(editing.id, { description: formData.description, value: formData.value || null })
        : await secretService.create({ name: formData.name.trim(), description: formData.description, value: formData.value })

      if (response?.isSuccess === false) {
        setFormError(response.messages?.map(m => m.message).join(' ') || 'Failed to save the secret.')
        return
      }

      closeForm()
      loadSecrets(true)
      await showSuccess(editing ? 'Secret updated' : 'Secret created')
    } catch (err) {
      setFormError(getApiErrorMessage(err, 'Failed to save the secret.'))
    } finally {
      setFormLoading(false)
    }
  }

  if (loading) return <SkeletonTable rows={8} columns={4} />
  if (error) return <div className="error">{error}</div>

  return (
    <div className="page role-list secret-list">
      <Modal {...modalProps} />

      <div className="page-header">
        <h1>
          <Icon name="key" size={28} />
          <span>Secrets</span>
          <span>({secrets.length})</span>
        </h1>
        <button className="create-btn" onClick={openCreate} disabled={!encryptionReady} title={encryptionReady ? undefined : 'The server has no encryption key'}>
          <Icon name="add" size={18} />
          <span>Create Secret</span>
        </button>
      </div>

      {settings && !encryptionReady && (
        <div className="secret-banner is-warning">
          <Icon name="warning" size={20} />
          <span>
            Secrets are not enabled on this server: it has no encryption key. Set <code>MilvaionConfig__Secrets__Database__EncryptionKey</code> to
            base64 of 32 random bytes (for example <code>openssl rand -base64 32</code>) on the API and restart it.
          </span>
        </div>
      )}

      <div className="secret-banner">
        <Icon name="info" size={20} />
        <span>
          Write <code>{'{{secret:name}}'}</code> inside a string in a job&apos;s data, for example an API key field. The value is stored encrypted,
          is never shown again, and is put into the job only when it is sent to a worker. Secrets belong to the current project.
        </span>
      </div>

      {secrets.length === 0 && !searchTerm ? (
        <div className="empty-state-card">
          <div className="empty-icon">
            <Icon name="key" size={64} />
          </div>
          <h3>No Secrets Yet</h3>
          <p>
            Keep API keys, passwords and tokens here instead of writing them into job data. Jobs reference them by name.
          </p>
          {encryptionReady && <button className="empty-action-btn" onClick={openCreate}>Create Your First Secret</button>}
        </div>
      ) : (
        <div className="mv-table-card">
          <TableToolbar>
            <TableSearch value={searchTerm} onChange={setSearchTerm} placeholder="Search secrets…" />
          </TableToolbar>

          <div className="mv-table-scroll">
            <table className="mv-table">
              <thead>
                <tr>
                  <th>Secret</th>
                  <th>Reference</th>
                  <th>Last changed</th>
                  <th className="mv-table-actions">Actions</th>
                </tr>
              </thead>
              <tbody>
                {secrets.map(secret => {
                  const reference = referenceFor(secret.name)
                  const changed = secret.auditInfo?.lastModificationDate || secret.auditInfo?.creationDate
                  const changedBy = secret.auditInfo?.lastModifierUserName || secret.auditInfo?.creatorUserName

                  return (
                    <tr key={secret.id} className="mv-table-row is-clickable" onClick={() => openEdit(secret)}>
                      <td>
                        <span className="mv-table-primary">{secret.name}</span>
                        {secret.description && <span className="mv-table-muted">{secret.description}</span>}
                      </td>
                      <td>
                        <button type="button" className="secret-reference" onClick={(e) => handleCopy(e, reference)} title="Copy reference">
                          {copied === reference ? 'Copied' : reference}
                          <Icon name={copied === reference ? 'check' : 'content_copy'} size={14} />
                        </button>
                      </td>
                      <td>
                        {changed ? new Date(changed).toLocaleString() : '—'}
                        {changedBy && <span className="mv-table-muted">{changedBy}</span>}
                      </td>
                      <td className="mv-table-actions">
                        <TableActions>
                          <ActionButton intent="edit" icon="edit" title="Edit" onClick={() => openEdit(secret)} />
                          <ActionButton intent="danger" icon="delete" title="Delete" onClick={() => handleDelete(secret)} />
                        </TableActions>
                      </td>
                    </tr>
                  )
                })}
              </tbody>
            </table>
          </div>

          <TableFooter totalCount={secrets.length} noun="secrets" />
        </div>
      )}

      {showFormModal && (
        <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) closeForm() }}>
          <div className="form-modal secret-form-modal">
            <div className="form-modal-header">
              <h2>{editing ? 'Edit Secret' : 'Create Secret'}</h2>
              <button className="modal-close-btn" onClick={closeForm}>
                <Icon name="close" size={20} />
              </button>
            </div>

            <div className="form-modal-body">
              {formError && <div className="form-error"><Icon name="error" size={16} /><span>{formError}</span></div>}

              <div className="form-group">
                <label htmlFor="secretName">Name {!editing && '*'}</label>
                <input
                  id="secretName"
                  type="text"
                  className="form-input"
                  value={formData.name}
                  onChange={(e) => setFormData(prev => ({ ...prev, name: e.target.value }))}
                  placeholder="e.g. claude-api-key"
                  disabled={!!editing}
                  autoComplete="off"
                  spellCheck={false}
                />
                <span className="field-hint">
                  {editing
                    ? 'The name cannot change, since jobs refer to it. Create a new secret to use another name.'
                    : <>Jobs use it as <code>{referenceFor(formData.name.trim().toLowerCase() || 'name')}</code>. Names are not case-sensitive.</>}
                </span>
              </div>

              <div className="form-group">
                <label htmlFor="secretDescription">Description</label>
                <input
                  id="secretDescription"
                  type="text"
                  className="form-input"
                  value={formData.description}
                  onChange={(e) => setFormData(prev => ({ ...prev, description: e.target.value }))}
                  placeholder="What is this secret for?"
                />
              </div>

              <div className="form-group">
                <label htmlFor="secretValue">{editing ? 'New value' : 'Value *'}</label>
                <div className="secret-value-row">
                  <input
                    id="secretValue"
                    type={showValue ? 'text' : 'password'}
                    className="form-input"
                    value={formData.value}
                    onChange={(e) => setFormData(prev => ({ ...prev, value: e.target.value }))}
                    placeholder={editing ? 'Leave empty to keep the current value' : 'Paste the secret value'}
                    autoComplete="new-password"
                    spellCheck={false}
                    disabled={!encryptionReady && !!editing}
                  />
                  <button type="button" className="secret-reveal-btn" onClick={() => setShowValue(v => !v)} title={showValue ? 'Hide' : 'Show'} aria-label={showValue ? 'Hide value' : 'Show value'}>
                    <Icon name={showValue ? 'visibility_off' : 'visibility'} size={18} />
                  </button>
                </div>
                <span className="field-hint">
                  Stored encrypted. It cannot be viewed after saving; to change it, type a new value.
                </span>
              </div>

              {editing?.auditInfo && <AuditInfoCard auditInfo={editing.auditInfo} inline />}
            </div>

            <div className="form-modal-footer">
              <button className="btn-cancel" onClick={closeForm}>Cancel</button>
              <button className="btn-submit" onClick={handleSubmit} disabled={formLoading}>
                {formLoading ? 'Saving...' : (editing ? 'Update Secret' : 'Create Secret')}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  )
}

export default SecretList
