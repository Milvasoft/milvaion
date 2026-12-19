import { useState, useEffect, useCallback } from 'react'
import { useTranslation } from 'react-i18next'
import aiUsageService from '../../services/aiUsageService'
import workflowService from '../../services/workflowService'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import Modal from '../../components/Modal'
import Select from '../../components/Select'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import TableActions, { ActionButton } from '../../components/TableActions'
import { PageHeader } from '../Settings/SettingsHubParts'
import { formatCost, formatNumber } from './aiUsageFormat'
// Shared list-page styling (header, table, form modal) lives in RoleList.css, scoped under .role-list.
import '../UserManagement/RoleList.css'
import './AiUsage.css'

// Values of the API enums, as keys of their labels.
const PERIODS = { 0: 'daily', 1: 'monthly' }
const ACTIONS = { 0: 'warn', 1: 'stop' }

const emptyBudget = () => ({ name: '', workflowId: '', period: 1, limit: '', action: 0, isEnabled: true })

/**
 * Spending limits for AI calls, with what each has spent in its current period. The usage
 * report itself stays on the AI Usage page.
 */
function AiBudgetList() {
  const { t } = useTranslation('ai')
  const [budgets, setBudgets] = useState([])
  const [workflows, setWorkflows] = useState([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)

  const [showFormModal, setShowFormModal] = useState(false)
  const [editing, setEditing] = useState(null)
  const [formData, setFormData] = useState(emptyBudget())
  const [formLoading, setFormLoading] = useState(false)
  const [formError, setFormError] = useState('')

  const { modalProps, showConfirm, showSuccess, showError } = useModal()

  const load = useCallback(async () => {
    try {
      setError(null)
      const budgetList = await aiUsageService.getBudgets()
      setBudgets(budgetList?.data || [])
    } catch (err) {
      setError(getApiErrorMessage(err, t('budgets.errors.load')))
    } finally {
      setLoading(false)
    }
  }, [t])

  useEffect(() => {
    load()
  }, [load])

  const loadWorkflows = () => {
    workflowService.getAll()
      .then(response => setWorkflows(response?.data?.data || response?.data || []))
      .catch(() => setWorkflows([]))
  }

  const setField = (field, value) => setFormData(prev => ({ ...prev, [field]: value }))

  const openForm = (budget) => {
    setEditing(budget)
    setFormData(budget
      ? { name: budget.name, workflowId: budget.workflowId || '', period: budget.period, limit: budget.limit, action: budget.action, isEnabled: budget.isEnabled }
      : emptyBudget())
    setFormError('')
    setShowFormModal(true)
    loadWorkflows()
  }

  const handleDelete = async (budget) => {
    const confirmed = await showConfirm(t('budgets.delete.message', { name: budget.name }), t('budgets.delete.title'), t('common:actions.delete'), t('common:actions.cancel'))
    if (!confirmed) return

    try {
      const response = await aiUsageService.deleteBudget(budget.id)
      if (response?.isSuccess === false) {
        await showError(response.messages?.[0]?.message || t('budgets.errors.delete'))
        return
      }
      reportToTour('ai budget deleted')
      await load()
      await showSuccess(t('budgets.toast.deleted'))
    } catch (err) {
      await showError(getApiErrorMessage(err, t('budgets.errors.delete')))
    }
  }

  const handleSubmit = async () => {
    if (!formData.name.trim()) {
      setFormError(t('budgets.validation.name'))
      return
    }
    if (!(Number(formData.limit) > 0)) {
      setFormError(t('budgets.validation.limit'))
      return
    }

    setFormLoading(true)
    setFormError('')

    const payload = {
      name: formData.name.trim(),
      workflowId: formData.workflowId || null,
      period: Number(formData.period),
      limit: Number(formData.limit),
      action: Number(formData.action),
      isEnabled: formData.isEnabled
    }

    try {
      const response = editing ? await aiUsageService.updateBudget(editing.id, payload) : await aiUsageService.createBudget(payload)

      if (response?.isSuccess === false) {
        setFormError(response.messages?.map(m => m.message).join(' ') || t('budgets.errors.save'))
        return
      }

      reportToTour('ai budget saved')
      setShowFormModal(false)
      load()
      await showSuccess(editing ? t('budgets.toast.updated') : t('budgets.toast.created'))
    } catch (err) {
      setFormError(getApiErrorMessage(err, t('budgets.errors.save')))
    } finally {
      setFormLoading(false)
    }
  }

  if (loading) return <SkeletonTable rows={4} columns={5} />
  if (error) return <div className="error">{error}</div>

  // Keeps the workflow of an existing budget selectable when the list could not be loaded.
  const workflowOptions = editing?.workflowId && !workflows.some(w => w.id === editing.workflowId)
    ? [{ id: editing.workflowId, name: editing.workflowName || editing.workflowId }, ...workflows]
    : workflows

  return (
    <div className="page role-list ai-usage ai-budgets">
      <Modal {...modalProps} />

      <PageHeader icon="savings" title={t('budgets.title')} count={budgets.length}>
        <button className="create-btn" data-tour="ai-budgets.new" onClick={() => openForm(null)}>
          <Icon name="add" size={18} />
          <span>{t('budgets.create')}</span>
        </button>
      </PageHeader>

      <div className="mv-table-card">
        <div className="mv-table-scroll">
          <table className="mv-table">
            <thead>
              <tr>
                <th>{t('budgets.columns.budget')}</th>
                <th>{t('budgets.columns.covers')}</th>
                <th>{t('budgets.columns.spent')}</th>
                <th>{t('budgets.columns.action')}</th>
                <th className="mv-table-actions">{t('common:fields.actions')}</th>
              </tr>
            </thead>
            <tbody>
              {budgets.length === 0 && <tr><td colSpan={5}>{t('budgets.empty')}</td></tr>}
              {budgets.map(budget => (
                <tr key={budget.id} className="mv-table-row is-clickable" onClick={() => openForm(budget)}>
                  <td>
                    <span className="mv-table-primary">{budget.name}</span>
                    <span className="mv-table-muted">{PERIODS[budget.period] ? t(`budgets.periods.${PERIODS[budget.period]}`) : budget.period}{budget.isEnabled ? '' : ` · ${t('budgets.disabled')}`}</span>
                  </td>
                  <td>{budget.workflowId ? (budget.workflowName || t('usage.deletedWorkflow')) : t('budgets.wholeProject')}</td>
                  <td className={`ai-usage-number${budget.spent >= budget.limit ? ' ai-usage-over' : ''}`}>
                    {t('budgets.spentOf', { spent: formatCost(budget.spent), limit: formatCost(budget.limit) })}
                    {budget.unknownCostCalls > 0 && <span className="mv-table-muted">{t('budgets.callsUnknown', { calls: formatNumber(budget.unknownCostCalls) })}</span>}
                  </td>
                  <td>{ACTIONS[budget.action] ? t(`budgets.actions.${ACTIONS[budget.action]}`) : budget.action}</td>
                  <td className="mv-table-actions">
                    <TableActions>
                      <ActionButton intent="edit" icon="edit" title={t('common:actions.edit')} onClick={() => openForm(budget)} />
                      <ActionButton intent="danger" icon="delete" title={t('common:actions.delete')} onClick={() => handleDelete(budget)} />
                    </TableActions>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </div>

      {showFormModal && (
        <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) setShowFormModal(false) }}>
          <div className="form-modal" role="dialog" aria-modal="true" aria-label={editing ? t('budgets.form.editTitle') : t('budgets.form.createTitle')}>
            <div className="form-modal-header">
              <h2>{editing ? t('budgets.form.editTitle') : t('budgets.form.createTitle')}</h2>
              <button className="modal-close-btn" onClick={() => setShowFormModal(false)} aria-label={t('common:actions.close')}>
                <Icon name="close" size={20} />
              </button>
            </div>

            <div className="form-modal-body" data-tour-scope="ai-budgets.form">
              {formError && <div className="form-error" role="alert"><Icon name="error" size={16} /><span>{formError}</span></div>}

              <div className="form-group">
                <label htmlFor="budgetName">{t('common:fields.name')} *</label>
                <input id="budgetName" type="text" className="form-input" value={formData.name} onChange={(e) => setField('name', e.target.value)} />
              </div>

              <div className="form-group">
                <label htmlFor="budgetWorkflow">{t('budgets.form.covers')}</label>
                <Select id="budgetWorkflow" className="form-input" value={formData.workflowId} onChange={(e) => setField('workflowId', e.target.value)}>
                  <option value="">{t('budgets.wholeProject')}</option>
                  {workflowOptions.map(workflow => <option key={workflow.id} value={workflow.id}>{workflow.name}</option>)}
                </Select>
              </div>

              <div className="form-group">
                <label htmlFor="budgetLimit"><InfoTip text={t('budgets.form.limitHint')} />{t('budgets.form.limit')} *</label>
                <input id="budgetLimit" type="number" min="0" step="any" className="form-input" value={formData.limit} onChange={(e) => setField('limit', e.target.value)} />
              </div>

              <div className="form-group">
                <label htmlFor="budgetPeriod"><InfoTip text={t('budgets.form.periodHint')} />{t('budgets.form.period')}</label>
                <Select id="budgetPeriod" className="form-input" value={formData.period} onChange={(e) => setField('period', Number(e.target.value))}>
                  {Object.entries(PERIODS).map(([value, key]) => <option key={value} value={value}>{t(`budgets.periods.${key}`)}</option>)}
                </Select>
              </div>

              <div className="form-group">
                <label htmlFor="budgetAction"><InfoTip text={Number(formData.action) === 1 ? t('budgets.form.stopHint') : t('budgets.form.warnHint')} />{t('budgets.form.whenReached')}</label>
                <Select id="budgetAction" className="form-input" value={formData.action} onChange={(e) => setField('action', Number(e.target.value))}>
                  <option value={0}>{t('budgets.form.warnOption')}</option>
                  <option value={1}>{t('budgets.form.stopOption')}</option>
                </Select>
              </div>

              <div className="form-group">
                <label className="ai-usage-check mv-switch">
                  <input type="checkbox" checked={formData.isEnabled} onChange={(e) => setField('isEnabled', e.target.checked)} />
                  <span>{t('common:values.enabled')}</span>
                </label>
              </div>
            </div>

            <div className="form-modal-footer">
              <button className="btn-cancel" onClick={() => setShowFormModal(false)}>{t('common:actions.cancel')}</button>
              <button className="btn-submit" data-tour="ai-budgets.save" onClick={handleSubmit} disabled={formLoading}>
                {formLoading ? t('common:state.saving') : (editing ? t('budgets.update') : t('budgets.create'))}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  )
}

export default AiBudgetList
