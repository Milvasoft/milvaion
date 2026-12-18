import { useState, useEffect, useCallback } from 'react'
import { useTranslation, Trans } from 'react-i18next'
import secretService from '../../services/secretService'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import Modal from '../../components/Modal'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { formatDateTimeIntl } from '../../i18n/format'
import AuditInfoCard from '../../components/AuditInfoCard'
import TableActions, { ActionButton } from '../../components/TableActions'
import { TableToolbar, TableSearch, TableFooter } from '../../components/TableParts'
// Shared list-page styling (header, table, form modal) lives in RoleList.css, scoped under .role-list.
import '../UserManagement/RoleList.css'
import './SecretList.css'
import { PageHeader } from '../Settings/SettingsHubParts'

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
  const { t } = useTranslation('secrets')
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
      setError(getApiErrorMessage(err, t('errors.load')))
    } finally {
      if (showLoading) setLoading(false)
    }
  }, [debouncedSearchTerm, t])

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
      t('delete.message', { name: secret.name, reference: referenceFor(secret.name) }),
      t('delete.title'),
      t('common:actions.delete'),
      t('common:actions.cancel')
    )
    if (!confirmed) return

    try {
      const response = await secretService.delete(secret.id)
      if (response?.isSuccess === false) {
        await showError(response.messages?.[0]?.message || t('errors.delete'))
        return
      }
      reportToTour('secret deleted')
      await loadSecrets(true)
      await showSuccess(t('toast.deleted'))
    } catch (err) {
      await showError(getApiErrorMessage(err, t('errors.delete')))
    }
  }

  const handleSubmit = async () => {
    if (!editing) {
      if (!NAME_PATTERN.test(formData.name.trim())) {
        setFormError(t('validation.name'))
        return
      }
      if (!formData.value) {
        setFormError(t('validation.value'))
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
        setFormError(response.messages?.map(m => m.message).join(' ') || t('errors.save'))
        return
      }

      reportToTour('secret saved')
      closeForm()
      loadSecrets(true)
      await showSuccess(editing ? t('toast.updated') : t('toast.created'))
    } catch (err) {
      setFormError(getApiErrorMessage(err, t('errors.save')))
    } finally {
      setFormLoading(false)
    }
  }

  if (loading) return <SkeletonTable rows={8} columns={4} />
  if (error) return <div className="error">{error}</div>

  return (
    <div className="page role-list secret-list">
      <Modal {...modalProps} />

      <PageHeader icon="key" title={t('title')} count={secrets.length}>
        <button className="create-btn" onClick={openCreate} data-tour="secrets.new" disabled={!encryptionReady} title={encryptionReady ? undefined : t('noEncryptionKey')}>
          <Icon name="add" size={18} />
          <span>{t('create')}</span>
        </button>
      </PageHeader>

      {settings && !encryptionReady && (
        <div className="secret-banner is-warning">
          <Icon name="warning" size={20} />
          <span>
            <Trans
              t={t}
              i18nKey="encryptionWarning"
              values={{ variable: 'FulowConfig__Secrets__Database__EncryptionKey', command: 'openssl rand -base64 32' }}
              components={{ code: <code /> }}
            />
          </span>
        </div>
      )}

      <div className="secret-banner">
        <Icon name="info" size={20} />
        <span>
          <Trans t={t} i18nKey="banner" values={{ example: '{{secret:name}}' }} components={{ code: <code /> }} />
        </span>
      </div>

      {secrets.length === 0 && !searchTerm ? (
        <div className="empty-state-card">
          <div className="empty-icon">
            <Icon name="key" size={64} />
          </div>
          <h3>{t('empty.title')}</h3>
          <p>{t('empty.text')}</p>
          {encryptionReady && <button className="empty-action-btn" onClick={openCreate}>{t('empty.action')}</button>}
        </div>
      ) : (
        <div className="mv-table-card">
          <TableToolbar>
            <TableSearch value={searchTerm} onChange={setSearchTerm} placeholder={t('search')} />
          </TableToolbar>

          <div className="mv-table-scroll">
            <table className="mv-table">
              <thead>
                <tr>
                  <th>{t('columns.secret')}</th>
                  <th>{t('columns.reference')}</th>
                  <th>{t('columns.lastChanged')}</th>
                  <th className="mv-table-actions">{t('common:fields.actions')}</th>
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
                        <button type="button" className="secret-reference" data-tour="secrets.copy-reference" onClick={(e) => handleCopy(e, reference)} title={t('copyReference')}>
                          {copied === reference ? t('common:actions.copied') : reference}
                          <Icon name={copied === reference ? 'check' : 'content_copy'} size={14} />
                        </button>
                      </td>
                      <td>
                        {formatDateTimeIntl(changed)}
                        {changedBy && <span className="mv-table-muted">{changedBy}</span>}
                      </td>
                      <td className="mv-table-actions">
                        <TableActions>
                          <ActionButton intent="edit" icon="edit" title={t('common:actions.edit')} onClick={() => openEdit(secret)} />
                          <ActionButton intent="danger" icon="delete" title={t('common:actions.delete')} onClick={() => handleDelete(secret)} />
                        </TableActions>
                      </td>
                    </tr>
                  )
                })}
              </tbody>
            </table>
          </div>

          <TableFooter totalCount={secrets.length} noun={t('noun')} />
        </div>
      )}

      {showFormModal && (
        <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) closeForm() }}>
          <div className="form-modal secret-form-modal" role="dialog" aria-modal="true" aria-label={editing ? t('form.editTitle') : t('form.createTitle')}>
            <div className="form-modal-header">
              <h2>{editing ? t('form.editTitle') : t('form.createTitle')}</h2>
              <button className="modal-close-btn" onClick={closeForm} aria-label={t('common:actions.close')}>
                <Icon name="close" size={20} />
              </button>
            </div>

            <div className="form-modal-body" data-tour-scope="secrets.form">
              {formError && <div className="form-error" role="alert"><Icon name="error" size={16} /><span>{formError}</span></div>}

              <div className="form-group">
                <label htmlFor="secretName">{editing && <InfoTip text={t('form.nameHintEdit')} />}{t('common:fields.name')} {!editing && '*'}</label>
                <input
                  id="secretName"
                  type="text"
                  className="form-input"
                  value={formData.name}
                  onChange={(e) => setFormData(prev => ({ ...prev, name: e.target.value }))}
                  placeholder={t('form.namePlaceholder')}
                  disabled={!!editing}
                  autoComplete="off"
                  spellCheck={false}
                />
                {!editing && (
                  <span className="field-hint">
                    <Trans t={t} i18nKey="form.nameHintNew" values={{ reference: referenceFor(formData.name.trim().toLowerCase() || t('form.nameExample')) }} components={{ code: <code /> }} />
                  </span>
                )}
              </div>

              <div className="form-group">
                <label htmlFor="secretDescription">{t('common:fields.description')}</label>
                <input
                  id="secretDescription"
                  type="text"
                  className="form-input"
                  value={formData.description}
                  onChange={(e) => setFormData(prev => ({ ...prev, description: e.target.value }))}
                  placeholder={t('form.descriptionPlaceholder')}
                />
              </div>

              <div className="form-group">
                <label htmlFor="secretValue"><InfoTip text={t('form.valueHint')} />{editing ? t('form.newValue') : `${t('common:fields.value')} *`}</label>
                <div className="secret-value-row">
                  <input
                    id="secretValue"
                    type={showValue ? 'text' : 'password'}
                    className="form-input"
                    value={formData.value}
                    onChange={(e) => setFormData(prev => ({ ...prev, value: e.target.value }))}
                    placeholder={editing ? t('form.keepCurrent') : t('form.valuePlaceholder')}
                    autoComplete="new-password"
                    spellCheck={false}
                    disabled={!encryptionReady && !!editing}
                  />
                  <button type="button" className="secret-reveal-btn" onClick={() => setShowValue(v => !v)} title={showValue ? t('form.hide') : t('form.show')} aria-label={showValue ? t('form.hideValue') : t('form.showValue')}>
                    <Icon name={showValue ? 'visibility_off' : 'visibility'} size={18} />
                  </button>
                </div>
              </div>

              {editing?.auditInfo && <AuditInfoCard auditInfo={editing.auditInfo} inline />}
            </div>

            <div className="form-modal-footer">
              <button className="btn-cancel" onClick={closeForm}>{t('common:actions.cancel')}</button>
              <button className="btn-submit" onClick={handleSubmit} data-tour="secrets.save" disabled={formLoading}>
                {formLoading ? t('common:state.saving') : (editing ? t('update') : t('create'))}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  )
}

export default SecretList
