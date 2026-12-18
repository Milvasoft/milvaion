import { useState, useEffect, useCallback } from 'react'
import { useTranslation, Trans } from 'react-i18next'
import kvService from '../../services/kvService'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import Modal from '../../components/Modal'
import JsonEditor from '../../components/JsonEditor'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { formatDateTimeIntl } from '../../i18n/format'
import TableActions, { ActionButton } from '../../components/TableActions'
import { TableToolbar, TableSearch, TableFooter } from '../../components/TableParts'
// Shared list-page styling (header, table, form modal) lives in RoleList.css, scoped under .role-list.
import '../UserManagement/RoleList.css'
import './KvList.css'
import { PageHeader } from '../Settings/SettingsHubParts'
import {
  DEFAULT_NAMESPACE,
  TTL_UNITS,
  buildSetPayload,
  expiryState,
  isVersionConflict,
  messageOf,
  valueText,
  valueTypeName,
} from './kvHelpers'

const emptyForm = () => ({ namespace: DEFAULT_NAMESPACE, key: '', valueText: '', ttlAmount: '', ttlUnit: 'never', version: null })

/**
 * The key/value store of the current project: watermarks, last ids and counters that jobs
 * (context.Kv) and workflows (KV nodes, kv('key')) keep between runs.
 */
function KvList() {
  const { t } = useTranslation('kv')
  const [entries, setEntries] = useState([])
  const [namespaces, setNamespaces] = useState([])
  const [namespace, setNamespace] = useState('')
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const [searchTerm, setSearchTerm] = useState('')
  const [debouncedSearchTerm, setDebouncedSearchTerm] = useState('')

  const [showFormModal, setShowFormModal] = useState(false)
  const [editing, setEditing] = useState(null)
  const [formData, setFormData] = useState(emptyForm())
  const [formLoading, setFormLoading] = useState(false)
  const [formError, setFormError] = useState('')
  const [conflict, setConflict] = useState(false)

  const { modalProps, showConfirm, showSuccess, showError } = useModal()

  useEffect(() => {
    const timer = setTimeout(() => setDebouncedSearchTerm(searchTerm), 400)
    return () => clearTimeout(timer)
  }, [searchTerm])

  const loadEntries = useCallback(async (showLoading = false) => {
    try {
      if (showLoading) setLoading(true)
      setError(null)

      const [list, spaces] = await Promise.all([
        kvService.getAll({ ...(debouncedSearchTerm ? { searchTerm: debouncedSearchTerm } : {}), ...(namespace ? { namespace } : {}) }),
        kvService.getNamespaces(),
      ])

      setEntries(list?.data?.data || list?.data || [])
      setNamespaces(spaces?.data || [])
    } catch (err) {
      setError(getApiErrorMessage(err, t('errors.load')))
    } finally {
      if (showLoading) setLoading(false)
    }
  }, [debouncedSearchTerm, namespace, t])

  useEffect(() => {
    loadEntries(true)
  }, [loadEntries])

  const openCreate = () => {
    setEditing(null)
    setFormData({ ...emptyForm(), namespace: namespace || DEFAULT_NAMESPACE })
    setFormError('')
    setConflict(false)
    setShowFormModal(true)
  }

  // The list shows a preview; the editor needs the whole value and its current version.
  const openEdit = async (entry) => {
    try {
      const response = await kvService.get(entry.namespace, entry.key)

      if (response?.isSuccess === false) {
        await showError(messageOf(response) || t('errors.load'))
        loadEntries(false)
        return
      }

      const full = response?.data
      setEditing(full)
      setFormData({ namespace: full.namespace, key: full.key, valueText: valueText(full.value), ttlAmount: '', ttlUnit: 'never', version: full.version })
      setFormError('')
      setConflict(false)
      setShowFormModal(true)
    } catch (err) {
      await showError(getApiErrorMessage(err, t('errors.load')))
    }
  }

  const closeForm = () => setShowFormModal(false)

  const handleDelete = async (entry) => {
    const confirmed = await showConfirm(
      t('delete.message', { key: entry.key, namespace: entry.namespace }),
      t('delete.title'),
      t('common:actions.delete'),
      t('common:actions.cancel')
    )
    if (!confirmed) return

    try {
      const response = await kvService.delete(entry.namespace, entry.key)
      if (response?.isSuccess === false) {
        await showError(messageOf(response) || t('errors.delete'))
        return
      }
      reportToTour('key deleted')
      await loadEntries(true)
      await showSuccess(t('toast.deleted'))
    } catch (err) {
      await showError(getApiErrorMessage(err, t('errors.delete')))
    }
  }

  const handleSubmit = async () => {
    // An edit keeps the expiry unless a new one is chosen: it is sent as it is now.
    const keepExpiry = editing?.expiresAt && formData.ttlUnit === 'never'
    const { payload, error: problem } = buildSetPayload(formData)

    if (problem) {
      setFormError(t(`validation.${problem}`))
      return
    }

    if (keepExpiry) {
      const left = Math.ceil((new Date(editing.expiresAt).getTime() - Date.now()) / 1000)
      if (left > 0) payload.ttlSeconds = left
    }

    setFormLoading(true)
    setFormError('')
    setConflict(false)

    try {
      const response = await kvService.set(payload)

      if (isVersionConflict(response)) {
        setConflict(true)
        setFormError(editing ? t('errors.conflict') : t('errors.exists'))
        return
      }

      if (response?.isSuccess === false) {
        setFormError(response.messages?.map(m => m.message).join(' ') || t('errors.save'))
        return
      }

      reportToTour('key saved')
      closeForm()
      loadEntries(true)
      await showSuccess(editing ? t('toast.updated') : t('toast.created'))
    } catch (err) {
      setFormError(getApiErrorMessage(err, t('errors.save')))
    } finally {
      setFormLoading(false)
    }
  }

  const reloadEditing = () => editing && openEdit(editing)

  if (loading) return <SkeletonTable rows={8} columns={5} />
  if (error) return <div className="error">{error}</div>

  return (
    <div className="page role-list kv-list">
      <Modal {...modalProps} />

      <PageHeader icon="database" title={t('title')} count={entries.length}>
        <button className="create-btn" onClick={openCreate} data-tour="kv-store.new">
          <Icon name="add" size={18} />
          <span>{t('create')}</span>
        </button>
      </PageHeader>

      <div className="kv-banner">
        <Icon name="info" size={20} />
        <span>
          <Trans t={t} i18nKey="banner" values={{ sdk: 'context.Kv.GetAsync("last-id")', expression: "{{ kv('last-id') }}" }} components={{ code: <code /> }} />
        </span>
      </div>

      {entries.length === 0 && !searchTerm && !namespace ? (
        <div className="empty-state-card">
          <div className="empty-icon">
            <Icon name="database" size={64} />
          </div>
          <h3>{t('empty.title')}</h3>
          <p>{t('empty.text')}</p>
          <button className="empty-action-btn" onClick={openCreate}>{t('empty.action')}</button>
        </div>
      ) : (
        <div className="mv-table-card">
          <TableToolbar>
            <TableSearch value={searchTerm} onChange={setSearchTerm} placeholder={t('search')} />
            <select className="form-input kv-namespace-filter" value={namespace} onChange={(e) => setNamespace(e.target.value)} aria-label={t('columns.namespace')}>
              <option value="">{t('allNamespaces')}</option>
              {namespaces.map(ns => <option key={ns.namespace} value={ns.namespace}>{t('namespaceOption', { namespace: ns.namespace, count: ns.count })}</option>)}
            </select>
          </TableToolbar>

          <div className="mv-table-scroll">
            <table className="mv-table">
              <thead>
                <tr>
                  <th>{t('columns.key')}</th>
                  <th>{t('columns.value')}</th>
                  <th>{t('columns.version')}</th>
                  <th>{t('columns.expires')}</th>
                  <th>{t('columns.updated')}</th>
                  <th className="mv-table-actions">{t('common:fields.actions')}</th>
                </tr>
              </thead>
              <tbody>
                {entries.map(entry => {
                  const expiry = expiryState(entry.expiresAt)

                  return (
                    <tr key={entry.id} className="mv-table-row is-clickable" onClick={() => openEdit(entry)}>
                      <td>
                        <span className="mv-table-primary kv-key">{entry.key}</span>
                        <span className="mv-table-muted">{entry.namespace}</span>
                      </td>
                      <td>
                        <code className="kv-preview" title={entry.valuePreview ?? ''}>{entry.valuePreview ?? t('largeValue', { size: entry.size })}</code>
                        <span className="mv-table-muted">{t(`types.${valueTypeName(entry.valueType)}`)}</span>
                      </td>
                      <td>v{entry.version}</td>
                      <td>
                        <span className={`kv-expiry is-${expiry}`}>{expiry === 'never' ? t('expiry.never') : formatDateTimeIntl(entry.expiresAt)}</span>
                      </td>
                      <td>
                        {formatDateTimeIntl(entry.updatedAt)}
                        {entry.updatedBy && <span className="mv-table-muted">{entry.updatedBy}</span>}
                      </td>
                      <td className="mv-table-actions">
                        <TableActions>
                          <ActionButton intent="edit" icon="edit" title={t('common:actions.edit')} onClick={() => openEdit(entry)} />
                          <ActionButton intent="danger" icon="delete" title={t('common:actions.delete')} onClick={() => handleDelete(entry)} />
                        </TableActions>
                      </td>
                    </tr>
                  )
                })}
              </tbody>
            </table>
          </div>

          <TableFooter totalCount={entries.length} noun={t('noun')} />
        </div>
      )}

      {showFormModal && (
        <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) closeForm() }}>
          <div className="form-modal kv-form-modal" role="dialog" aria-modal="true" aria-label={editing ? t('form.editTitle', { version: editing.version }) : t('form.createTitle')}>
            <div className="form-modal-header">
              <h2>{editing ? t('form.editTitle', { version: editing.version }) : t('form.createTitle')}</h2>
              <button className="modal-close-btn" onClick={closeForm} aria-label={t('common:actions.close')}>
                <Icon name="close" size={20} />
              </button>
            </div>

            <div className="form-modal-body" data-tour-scope="kv-store.form">
              {formError && (
                <div className="form-error" role="alert">
                  <Icon name="error" size={16} />
                  <span>{formError}</span>
                  {conflict && editing && <button type="button" className="kv-link-btn" onClick={reloadEditing}>{t('form.reload')}</button>}
                </div>
              )}

              <div className="kv-form-row">
                <div className="form-group">
                  <label htmlFor="kvNamespace">{t('columns.namespace')}</label>
                  <input
                    id="kvNamespace"
                    type="text"
                    className="form-input"
                    value={formData.namespace}
                    onChange={(e) => setFormData(prev => ({ ...prev, namespace: e.target.value }))}
                    disabled={!!editing}
                    list="kvNamespaces"
                    autoComplete="off"
                    spellCheck={false}
                  />
                  <datalist id="kvNamespaces">
                    {namespaces.map(ns => <option key={ns.namespace} value={ns.namespace} />)}
                  </datalist>
                </div>

                <div className="form-group">
                  <label htmlFor="kvKey">{t('columns.key')} *</label>
                  <input
                    id="kvKey"
                    type="text"
                    className="form-input"
                    value={formData.key}
                    onChange={(e) => setFormData(prev => ({ ...prev, key: e.target.value }))}
                    placeholder={t('form.keyPlaceholder')}
                    disabled={!!editing}
                    autoComplete="off"
                    spellCheck={false}
                  />
                </div>
              </div>

              <JsonEditor
                name="kvValue"
                label={t('columns.value')}
                required
                rows={10}
                value={formData.valueText}
                onChange={(e) => setFormData(prev => ({ ...prev, valueText: e.target.value }))}
                placeholder={t('form.valuePlaceholder')}
                hint={t('form.valueHint')}
              />

              <div className="form-group">
                <label htmlFor="kvTtl">{!editing?.expiresAt && <InfoTip text={t('form.ttlHint')} />}{t('form.ttl')}</label>
                <div className="kv-ttl-row">
                  <input
                    id="kvTtl"
                    type="number"
                    min="1"
                    className="form-input"
                    value={formData.ttlAmount}
                    onChange={(e) => setFormData(prev => ({ ...prev, ttlAmount: e.target.value }))}
                    disabled={formData.ttlUnit === 'never'}
                  />
                  <select className="form-input" value={formData.ttlUnit} onChange={(e) => setFormData(prev => ({ ...prev, ttlUnit: e.target.value }))} aria-label={t('form.ttlUnit')}>
                    {Object.keys(TTL_UNITS).map(unit => <option key={unit} value={unit}>{t(`form.units.${unit}`)}</option>)}
                  </select>
                </div>
                {editing?.expiresAt && (
                  <span className="field-hint">{t('form.ttlHintKeep', { at: formatDateTimeIntl(editing.expiresAt) })}</span>
                )}
              </div>

              {editing && (
                <p className="field-hint">{t('form.lastWrite', { by: editing.updatedBy || '—', at: formatDateTimeIntl(editing.updatedAt || editing.createdAt) })}</p>
              )}
            </div>

            <div className="form-modal-footer">
              <button className="btn-cancel" onClick={closeForm}>{t('common:actions.cancel')}</button>
              <button className="btn-submit" onClick={handleSubmit} data-tour="kv-store.save" disabled={formLoading}>
                {formLoading ? t('common:state.saving') : (editing ? t('update') : t('create'))}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  )
}

export default KvList
