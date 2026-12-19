import { useState, useEffect, useCallback } from 'react'
import { useTranslation } from 'react-i18next'
import assistantService from '../../services/assistantService'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import Modal from '../../components/Modal'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { userCan } from '../../utils/permissions'
import TableActions, { ActionButton } from '../../components/TableActions'
import { PageHeader } from '../Settings/SettingsHubParts'
import { formatDateTime } from '../../utils/dateUtils'
import useDataChanged from '../../hooks/useDataChanged'
// Shared list-page styling (header, table, form modal) lives in RoleList.css, scoped under .role-list.
import '../UserManagement/RoleList.css'
import '../AiUsage/AiUsage.css'

const MAX_TEXT = 1000
const emptyMemory = () => ({ topic: '', text: '', forProject: false })

/**
 * What the assistant remembers between conversations: the user's own memories and those for everybody in the project.
 * The assistant saves them when asked to remember something; here they can be read, corrected and removed.
 */
function AiMemoryList() {
  const { t } = useTranslation('ai')
  const [memories, setMemories] = useState([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)

  const [showFormModal, setShowFormModal] = useState(false)
  const [editing, setEditing] = useState(null)
  const [formData, setFormData] = useState(emptyMemory())
  const [formLoading, setFormLoading] = useState(false)
  const [formError, setFormError] = useState('')

  const { modalProps, showConfirm, showSuccess, showError } = useModal()
  const canManageProject = userCan('AiAssistantManagement.ManageMemory')

  const load = useCallback(async () => {
    try {
      setError(null)
      const response = await assistantService.getMemories()
      setMemories(response?.data || [])
    } catch (err) {
      setError(getApiErrorMessage(err, t('memory.errors.load')))
    } finally {
      setLoading(false)
    }
  }, [t])

  useDataChanged(() => load())

  useEffect(() => {
    load()
  }, [load])

  const setField = (field, value) => setFormData(prev => ({ ...prev, [field]: value }))
  const canChange = (memory) => !memory.forProject || canManageProject

  const openForm = (memory) => {
    if (memory && !canChange(memory)) return
    setEditing(memory)
    setFormData(memory ? { topic: memory.topic || '', text: memory.text || '', forProject: memory.forProject } : emptyMemory())
    setFormError('')
    setShowFormModal(true)
  }

  const handleDelete = async (memory) => {
    const confirmed = await showConfirm(t('memory.delete.message'), t('memory.delete.title'), t('common:actions.delete'), t('common:actions.cancel'))
    if (!confirmed) return

    try {
      const response = await assistantService.deleteMemory(memory.id, memory.forProject)
      if (response?.isSuccess === false) {
        await showError(response.messages?.[0]?.message || t('memory.errors.delete'))
        return
      }
      reportToTour('memory deleted')
      await load()
    } catch (err) {
      await showError(getApiErrorMessage(err, t('memory.errors.delete')))
    }
  }

  const handleSubmit = async () => {
    if (!formData.text.trim()) {
      setFormError(t('memory.validation.text'))
      return
    }

    setFormLoading(true)
    setFormError('')

    try {
      const response = await assistantService.saveMemory({
        id: editing?.id || null,
        forProject: editing ? editing.forProject : formData.forProject,
        topic: formData.topic.trim() || null,
        text: formData.text.trim()
      })

      if (response?.isSuccess === false) {
        setFormError(response.messages?.map(m => m.message).join(' ') || t('memory.errors.save'))
        return
      }

      reportToTour('memory saved')
      setShowFormModal(false)
      load()
      await showSuccess(editing ? t('memory.toast.updated') : t('memory.toast.created'))
    } catch (err) {
      setFormError(getApiErrorMessage(err, t('memory.errors.save')))
    } finally {
      setFormLoading(false)
    }
  }

  if (loading) return <SkeletonTable rows={4} columns={4} />
  if (error) return <div className="error">{error}</div>

  return (
    <div className="page role-list ai-usage ai-memory">
      <Modal {...modalProps} />

      <PageHeader icon="psychology" title={t('memory.title')} count={memories.length}>
        <button className="create-btn" data-tour="ai-memory.new" onClick={() => openForm(null)}>
          <Icon name="add" size={18} />
          <span>{t('memory.create')}</span>
        </button>
      </PageHeader>

      <div className="mv-table-card">
        <div className="mv-table-scroll">
          <table className="mv-table">
            <thead>
              <tr>
                <th>{t('memory.columns.memory')}</th>
                <th>{t('memory.columns.scope')}</th>
                <th>{t('memory.columns.updated')}</th>
                <th className="mv-table-actions">{t('common:fields.actions')}</th>
              </tr>
            </thead>
            <tbody>
              {memories.length === 0 && <tr><td colSpan={4}>{t('memory.empty')}</td></tr>}
              {memories.map(memory => (
                <tr key={memory.id} className={`mv-table-row${canChange(memory) ? ' is-clickable' : ''}`} onClick={() => openForm(memory)}>
                  <td>
                    {memory.topic && <span className="mv-table-primary">{memory.topic}</span>}
                    <span className={memory.topic ? 'mv-table-muted' : 'mv-table-primary'}>{memory.text}</span>
                  </td>
                  <td>
                    <span>{memory.forProject ? t('memory.scope.project') : t('memory.scope.personal')}</span>
                    {memory.savedBy && <span className="mv-table-muted">{memory.savedBy}</span>}
                  </td>
                  <td>{formatDateTime(memory.updatedAt)}</td>
                  <td className="mv-table-actions" onClick={(e) => e.stopPropagation()}>
                    {canChange(memory) && (
                      <TableActions>
                        <ActionButton intent="edit" icon="edit" title={t('common:actions.edit')} onClick={() => openForm(memory)} />
                        <ActionButton intent="danger" icon="delete" title={t('common:actions.delete')} onClick={() => handleDelete(memory)} />
                      </TableActions>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </div>

      {showFormModal && (
        <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) setShowFormModal(false) }}>
          <div className="form-modal" role="dialog" aria-modal="true" aria-label={editing ? t('memory.form.editTitle') : t('memory.form.createTitle')}>
            <div className="form-modal-header">
              <h2>{editing ? t('memory.form.editTitle') : t('memory.form.createTitle')}</h2>
              <button className="modal-close-btn" onClick={() => setShowFormModal(false)} aria-label={t('common:actions.close')}>
                <Icon name="close" size={20} />
              </button>
            </div>

            <div className="form-modal-body" data-tour-scope="ai-memory.form">
              {formError && <div className="form-error" role="alert"><Icon name="error" size={16} /><span>{formError}</span></div>}

              <div className="form-group">
                <label htmlFor="memoryTopic"><InfoTip text={t('memory.form.topicHint')} />{t('memory.form.topic')}</label>
                <input id="memoryTopic" type="text" maxLength={100} className="form-input" value={formData.topic} onChange={(e) => setField('topic', e.target.value)} />
              </div>

              <div className="form-group">
                <label htmlFor="memoryText"><InfoTip text={t('memory.form.textHint')} />{t('memory.form.text')} *</label>
                <textarea id="memoryText" rows={4} maxLength={MAX_TEXT} className="form-input" value={formData.text} onChange={(e) => setField('text', e.target.value)} />
              </div>

              {!editing && canManageProject && (
                <div className="form-group">
                  <label className="ai-usage-check mv-switch">
                    <input type="checkbox" checked={formData.forProject} onChange={(e) => setField('forProject', e.target.checked)} />
                    <InfoTip text={t('memory.form.forProjectHint')} />
                    <span>{t('memory.form.forProject')}</span>
                  </label>
                </div>
              )}
            </div>

            <div className="form-modal-footer">
              <button className="btn-cancel" onClick={() => setShowFormModal(false)}>{t('common:actions.cancel')}</button>
              <button className="btn-submit" data-tour="ai-memory.save" onClick={handleSubmit} disabled={formLoading}>
                {formLoading ? t('common:state.saving') : t('common:actions.save')}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  )
}

export default AiMemoryList
