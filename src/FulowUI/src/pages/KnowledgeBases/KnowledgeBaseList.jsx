import { useState, useEffect, useCallback } from 'react'
import { useSearchParams } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import knowledgeBaseService from '../../services/knowledgeBaseService'
import aiConnectionService from '../../services/aiConnectionService'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import Modal from '../../components/Modal'
import Select from '../../components/Select'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { userCan } from '../../utils/permissions'
import { formatNumber } from '../../i18n/format'
import TableActions, { ActionButton } from '../../components/TableActions'
import { TableEmpty, TableFooter } from '../../components/TableParts'
import { PageHeader } from '../Settings/SettingsHubParts'
import KnowledgeBaseDetail from './KnowledgeBaseDetail'
import {
  CHUNK_SIZE_RANGE, EMBEDDING_MODELS, MAX_DIMENSIONS,
  emptyKnowledgeBaseForm, knowledgeBaseForm, knowledgeBaseFormProblem, knowledgeBasePayload,
} from './knowledgeBases'
// Shared list-page styling (header, table, form modal) lives in RoleList.css, scoped under .role-list.
import '../UserManagement/RoleList.css'
import '../Secrets/SecretList.css'
import './KnowledgeBases.css'

/**
 * Knowledge bases of the project: documents cut into chunks and embedded through an AI
 * connection, which agents and workflow steps search by meaning. A base opens into its documents.
 */
function KnowledgeBaseList() {
  const { t } = useTranslation('knowledge')
  const [bases, setBases] = useState([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const [openId, setOpenId] = useState(null)
  const [connectionNames, setConnectionNames] = useState(null)

  const [showFormModal, setShowFormModal] = useState(false)
  const [editing, setEditing] = useState(null)
  const [formData, setFormData] = useState(emptyKnowledgeBaseForm())
  const [formLoading, setFormLoading] = useState(false)
  const [formError, setFormError] = useState('')

  const { modalProps, showConfirm, showSuccess, showError } = useModal()

  const canCreate = userCan('KnowledgeBaseManagement.Create')
  const canUpdate = userCan('KnowledgeBaseManagement.Update')
  const canDelete = userCan('KnowledgeBaseManagement.Delete')

  const load = useCallback(async () => {
    try {
      setError(null)
      const response = await knowledgeBaseService.getAll()
      setBases(response?.data?.data || response?.data || [])
    } catch (err) {
      setError(getApiErrorMessage(err, t('errors.load')))
    } finally {
      setLoading(false)
    }
  }, [t])

  useEffect(() => {
    load()
  }, [load])

  // Without the permission to list AI connections the name is typed by hand.
  const loadConnections = () => {
    aiConnectionService.getAll()
      .then(response => setConnectionNames((response?.data?.data || response?.data || []).map(c => c.name)))
      .catch(() => setConnectionNames(null))
  }

  const setField = (field, value) => setFormData(prev => ({ ...prev, [field]: value }))

  const openForm = (base) => {
    setEditing(base)
    setFormData(base ? knowledgeBaseForm(base) : emptyKnowledgeBaseForm())
    setFormError('')
    setShowFormModal(true)
    loadConnections()
  }

  // ?open=<id> (a link from the command palette) opens that base once the list is there; the address
  // then drops it, so a refresh shows the list.
  const [searchParams, setSearchParams] = useSearchParams()
  const wantedId = searchParams.get('open')

  useEffect(() => {
    if (!wantedId || loading) return
    const wanted = bases.find(base => String(base.id) === wantedId)
    if (wanted) setOpenId(wanted.id)
    setSearchParams(previous => {
      const next = new URLSearchParams(previous)
      next.delete('open')
      return next
    }, { replace: true })
  }, [wantedId, loading, bases, setSearchParams])

  const handleDelete = async (base) => {
    const confirmed = await showConfirm(
      t('delete.message', { name: base.name, count: base.documentCount ?? 0 }),
      t('delete.title'),
      t('common:actions.delete'),
      t('common:actions.cancel')
    )
    if (!confirmed) return

    try {
      const response = await knowledgeBaseService.delete(base.id)
      if (response?.isSuccess === false) {
        await showError(response.messages?.[0]?.message || t('errors.delete'))
        return
      }
      reportToTour('knowledge base deleted')
      if (openId === base.id) setOpenId(null)
      await load()
      await showSuccess(t('toast.deleted'))
    } catch (err) {
      await showError(getApiErrorMessage(err, t('errors.delete')))
    }
  }

  const handleSubmit = async () => {
    const problem = knowledgeBaseFormProblem(formData, { isNew: !editing })
    if (problem) {
      setFormError(t(`validation.${problem}`, { min: CHUNK_SIZE_RANGE[0], max: CHUNK_SIZE_RANGE[1], maxDimensions: MAX_DIMENSIONS }))
      return
    }

    setFormLoading(true)
    setFormError('')

    const payload = knowledgeBasePayload(editing ? { ...formData, name: editing.name } : formData)

    try {
      const response = editing
        ? await knowledgeBaseService.update(editing.id, payload)
        : await knowledgeBaseService.create(payload)

      if (response?.isSuccess === false) {
        setFormError(response.messages?.map(m => m.message).join(' ') || t('errors.save'))
        return
      }

      reportToTour('knowledge base saved')
      setShowFormModal(false)
      load()
      await showSuccess(editing ? t('toast.updated') : t('toast.created'))
    } catch (err) {
      setFormError(getApiErrorMessage(err, t('errors.save')))
    } finally {
      setFormLoading(false)
    }
  }

  // Locked once the base has documents: their vectors were made with this model and size.
  const embeddingLocked = !!editing && (editing.documentCount ?? 0) > 0

  // Keeps a connection that was deleted meanwhile visible in the list.
  const connectionOptions = connectionNames && formData.connectionName && !connectionNames.includes(formData.connectionName)
    ? [formData.connectionName, ...connectionNames]
    : connectionNames

  const renderForm = () => {
    return (
      <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) setShowFormModal(false) }}>
        <div className="form-modal knowledge-base-form-modal" role="dialog" aria-modal="true" aria-label={editing ? t('form.editTitle') : t('form.createTitle')}>
          <div className="form-modal-header">
            <h2>{editing ? t('form.editTitle') : t('form.createTitle')}</h2>
            <button className="modal-close-btn" onClick={() => setShowFormModal(false)} aria-label={t('common:actions.close')}>
              <Icon name="close" size={20} />
            </button>
          </div>

          <div className="form-modal-body" data-tour-scope="kb.form">
            {formError && <div className="form-error" role="alert"><Icon name="error" size={16} /><span>{formError}</span></div>}

            <div className="form-group">
              <label htmlFor="kbName"><InfoTip text={editing ? t('form.nameHintEdit') : t('form.nameHint')} />{t('common:fields.name')} {!editing && '*'}</label>
              <input id="kbName" type="text" className="form-input" value={formData.name} onChange={(e) => setField('name', e.target.value)} placeholder={t('form.namePlaceholder')} disabled={!!editing} autoComplete="off" spellCheck={false} />
            </div>

            <div className="form-group">
              <label htmlFor="kbDescription">{t('common:fields.description')}</label>
              <input id="kbDescription" type="text" className="form-input" value={formData.description} onChange={(e) => setField('description', e.target.value)} placeholder={t('form.descriptionPlaceholder')} />
            </div>

            <div className="form-group">
              <label htmlFor="kbConnection"><InfoTip text={t('form.connectionHint')} />{t('form.connection')} *</label>
              {connectionOptions ? (
                <Select id="kbConnection" className="form-input" value={formData.connectionName} onChange={(e) => setField('connectionName', e.target.value)}>
                  <option value="">{t('form.chooseConnection')}</option>
                  {connectionOptions.map(name => <option key={name} value={name}>{name}</option>)}
                </Select>
              ) : (
                <input id="kbConnection" type="text" className="form-input" value={formData.connectionName} onChange={(e) => setField('connectionName', e.target.value)} placeholder={t('form.connectionPlaceholder')} autoComplete="off" spellCheck={false} />
              )}
            </div>

            <div className="knowledge-base-row">
              <div className="form-group">
                <label htmlFor="kbModel"><InfoTip text={embeddingLocked ? t('form.lockedHint') : t('form.embeddingModelHint')} />{t('form.embeddingModel')} *</label>
                <input id="kbModel" type="text" className="form-input" list="kbModelSuggestions" value={formData.embeddingModel} onChange={(e) => setField('embeddingModel', e.target.value)} placeholder="text-embedding-3-small" disabled={embeddingLocked} autoComplete="off" spellCheck={false} />
                <datalist id="kbModelSuggestions">
                  {EMBEDDING_MODELS.map(m => <option key={m.model} value={m.model}>{m.provider}</option>)}
                </datalist>
              </div>

              <div className="form-group">
                <label htmlFor="kbDimensions"><InfoTip text={embeddingLocked ? t('form.lockedHint') : t('form.dimensionsHint')} />{t('form.dimensions')}</label>
                <input id="kbDimensions" type="number" min="1" max={MAX_DIMENSIONS} step="1" className="form-input" value={formData.dimensions} onChange={(e) => setField('dimensions', e.target.value)} placeholder={t('form.dimensionsPlaceholder')} disabled={embeddingLocked} />
              </div>
            </div>

            <div className="knowledge-base-row">
              <div className="form-group">
                <label htmlFor="kbChunkSize"><InfoTip text={t('form.chunkSizeHint')} />{t('form.chunkSize')}</label>
                <input id="kbChunkSize" type="number" min={CHUNK_SIZE_RANGE[0]} max={CHUNK_SIZE_RANGE[1]} step="50" className="form-input" value={formData.chunkSize} onChange={(e) => setField('chunkSize', e.target.value)} />
              </div>

              <div className="form-group">
                <label htmlFor="kbChunkOverlap"><InfoTip text={t('form.chunkOverlapHint')} />{t('form.chunkOverlap')}</label>
                <input id="kbChunkOverlap" type="number" min="0" step="10" className="form-input" value={formData.chunkOverlap} onChange={(e) => setField('chunkOverlap', e.target.value)} />
              </div>
            </div>
          </div>

          <div className="form-modal-footer">
            <button className="btn-cancel" onClick={() => setShowFormModal(false)}>{t('common:actions.cancel')}</button>
            <button className="btn-submit" data-tour="kb.save" onClick={handleSubmit} disabled={formLoading}>
              {formLoading ? t('common:state.saving') : (editing ? t('update') : t('create'))}
            </button>
          </div>
        </div>
      </div>
    )
  }
  if (loading) return <SkeletonTable rows={6} columns={4} />

  const opened = openId ? bases.find(b => b.id === openId) : null

  if (opened) {
    return (
      <div className="page role-list secret-list knowledge-base-list">
        <KnowledgeBaseDetail
          base={opened}
          canUpdate={canUpdate}
          onBack={() => setOpenId(null)}
          onEdit={canUpdate ? () => openForm(opened) : null}
          onChanged={load}
        />
        {showFormModal && renderForm()}
      </div>
    )
  }

  if (error && bases.length === 0) return <div className="error">{error}</div>



  return (
    <div className="page role-list secret-list knowledge-base-list">
      <Modal {...modalProps} />

      <PageHeader icon="menu_book" title={t('title')} count={bases.length}>
        {canCreate && (
          <button className="create-btn" data-tour="kb.new" onClick={() => openForm(null)}>
            <Icon name="add" size={18} />
            <span>{t('create')}</span>
          </button>
        )}
      </PageHeader>

      {bases.length === 0 ? (
        <div className="empty-state-card">
          <div className="empty-icon">
            <Icon name="menu_book" size={64} />
          </div>
          <h3>{t('empty.title')}</h3>
          <p>{t('empty.text')}</p>
          {canCreate && <button className="empty-action-btn" onClick={() => openForm(null)}>{t('empty.action')}</button>}
        </div>
      ) : (
        <div className="mv-table-card">
          <div className="mv-table-scroll">
            <table className="mv-table">
              <thead>
                <tr>
                  <th>{t('columns.base')}</th>
                  <th>{t('columns.embedding')}</th>
                  <th>{t('columns.documents')}</th>
                  <th className="mv-table-actions">{t('common:fields.actions')}</th>
                </tr>
              </thead>
              <tbody>
                {error && <TableEmpty colSpan={4} icon="error" message={error} />}
                {bases.map(base => (
                  <tr key={base.id} className="mv-table-row is-clickable" onClick={() => setOpenId(base.id)}>
                    <td>
                      <span className="mv-table-primary">{base.name}</span>
                      {base.description && <span className="mv-table-muted">{base.description}</span>}
                    </td>
                    <td>
                      {base.connectionName}
                      <span className="mv-table-muted">
                        {base.embeddingModel}{base.dimensions ? ` · ${t('dimensionsShort', { count: base.dimensions })}` : ''}
                      </span>
                    </td>
                    <td>
                      {t('documentCount', { count: base.documentCount ?? 0, formatted: formatNumber(base.documentCount ?? 0) })}
                      <span className="mv-table-muted">{t('chunkCount', { count: base.chunkCount ?? 0, formatted: formatNumber(base.chunkCount ?? 0) })}</span>
                    </td>
                    <td className="mv-table-actions">
                      <TableActions>
                        <ActionButton intent="primary" icon="folder_open" title={t('open')} data-tour="kb.open" onClick={() => setOpenId(base.id)} />
                        {canUpdate && <ActionButton intent="edit" icon="edit" title={t('common:actions.edit')} onClick={() => openForm(base)} />}
                        {canDelete && <ActionButton intent="danger" icon="delete" title={t('common:actions.delete')} onClick={() => handleDelete(base)} />}
                      </TableActions>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>

          <TableFooter totalCount={bases.length} noun={t('noun')} />
        </div>
      )}

      {showFormModal && renderForm()}
    </div>
  )
}

export default KnowledgeBaseList
