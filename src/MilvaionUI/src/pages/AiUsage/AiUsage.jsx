import { useState, useEffect, useCallback } from 'react'
import { Link } from 'react-router-dom'
import PropTypes from 'prop-types'
import aiUsageService from '../../services/aiUsageService'
import workflowService from '../../services/workflowService'
import Icon from '../../components/Icon'
import Modal from '../../components/Modal'
import Select from '../../components/Select'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import TableActions, { ActionButton } from '../../components/TableActions'
// Shared list-page styling (header, table, form modal) lives in RoleList.css, scoped under .role-list.
import '../UserManagement/RoleList.css'
import './AiUsage.css'

const RANGES = [
  { days: 1, label: 'Last 24 hours' },
  { days: 7, label: 'Last 7 days' },
  { days: 30, label: 'Last 30 days' },
  { days: 90, label: 'Last 90 days' }
]

const PERIODS = { 0: 'Daily', 1: 'Monthly' }
const ACTIONS = { 0: 'Warn', 1: 'Stop' }

const emptyBudget = () => ({ name: '', workflowId: '', period: 1, limit: '', action: 0, isEnabled: true })

const formatNumber = (value) => (value ?? 0).toLocaleString()

// Unknown is not zero, so it is never shown as a number.
const formatCost = (cost) => (cost === null || cost === undefined ? 'Unknown' : Number(cost).toLocaleString(undefined, { maximumFractionDigits: 6 }))

function CostCell({ row }) {
  return (
    <>
      {formatCost(row.cost)}
      {row.unknownCostCalls > 0 && <span className="mv-table-muted">{formatNumber(row.unknownCostCalls)} of {formatNumber(row.calls)} calls unknown</span>}
    </>
  )
}

CostCell.propTypes = { row: PropTypes.object.isRequired }

function UsageTable({ title, rows, nameOf, keyOf, empty }) {
  return (
    <section className="ai-usage-section">
      <h2>{title}</h2>
      <div className="mv-table-card">
        <div className="mv-table-scroll">
          <table className="mv-table">
            <thead>
              <tr>
                <th>Name</th>
                <th>Calls</th>
                <th>Input tokens</th>
                <th>Output tokens</th>
                <th>Cost</th>
              </tr>
            </thead>
            <tbody>
              {rows.length === 0 && <tr><td colSpan={5}>{empty}</td></tr>}
              {rows.map(row => (
                <tr key={keyOf(row)} className="mv-table-row">
                  <td>{nameOf(row)}</td>
                  <td className="ai-usage-number">{formatNumber(row.calls)}</td>
                  <td className="ai-usage-number">{formatNumber(row.inputTokens)}</td>
                  <td className="ai-usage-number">{formatNumber(row.outputTokens)}</td>
                  <td className="ai-usage-number"><CostCell row={row} /></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </div>
    </section>
  )
}

UsageTable.propTypes = {
  title: PropTypes.string.isRequired,
  rows: PropTypes.array.isRequired,
  nameOf: PropTypes.func.isRequired,
  keyOf: PropTypes.func.isRequired,
  empty: PropTypes.string.isRequired
}

function AiUsage() {
  const [days, setDays] = useState(30)
  const [summary, setSummary] = useState(null)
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

      const to = new Date()
      const from = new Date(to.getTime() - days * 24 * 60 * 60 * 1000)
      const [usage, budgetList] = await Promise.all([
        aiUsageService.getSummary({ from: from.toISOString(), to: to.toISOString() }),
        aiUsageService.getBudgets()
      ])

      setSummary(usage?.data || null)
      setBudgets(budgetList?.data || [])
    } catch (err) {
      setError(getApiErrorMessage(err, 'Failed to load AI usage'))
    } finally {
      setLoading(false)
    }
  }, [days])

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
    const confirmed = await showConfirm(`The budget "${budget.name}" will be deleted. Recorded usage is kept.`, 'Delete AI Budget', 'Delete', 'Cancel')
    if (!confirmed) return

    try {
      const response = await aiUsageService.deleteBudget(budget.id)
      if (response?.isSuccess === false) {
        await showError(response.messages?.[0]?.message || 'Failed to delete the budget.')
        return
      }
      await load()
      await showSuccess('AI budget deleted')
    } catch (err) {
      await showError(getApiErrorMessage(err, 'Failed to delete the budget.'))
    }
  }

  const handleSubmit = async () => {
    if (!formData.name.trim()) {
      setFormError('Name is required.')
      return
    }
    if (!(Number(formData.limit) > 0)) {
      setFormError('Limit must be greater than zero.')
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
        setFormError(response.messages?.map(m => m.message).join(' ') || 'Failed to save the budget.')
        return
      }

      setShowFormModal(false)
      load()
      await showSuccess(editing ? 'AI budget updated' : 'AI budget created')
    } catch (err) {
      setFormError(getApiErrorMessage(err, 'Failed to save the budget.'))
    } finally {
      setFormLoading(false)
    }
  }

  if (loading) return <SkeletonTable rows={8} columns={5} />
  if (error) return <div className="error">{error}</div>

  const project = summary?.project || { calls: 0, inputTokens: 0, outputTokens: 0, cost: 0, unknownCostCalls: 0 }

  // Keeps the workflow of an existing budget selectable when the list could not be loaded.
  const workflowOptions = editing?.workflowId && !workflows.some(w => w.id === editing.workflowId)
    ? [{ id: editing.workflowId, name: editing.workflowName || editing.workflowId }, ...workflows]
    : workflows

  return (
    <div className="page role-list ai-usage">
      <Modal {...modalProps} />

      <div className="page-header">
        <h1>
          <Icon name="monitoring" size={28} />
          <span>AI Usage</span>
        </h1>
        <Select className="form-input ai-usage-range" value={days} onChange={(e) => setDays(Number(e.target.value))} aria-label="Time range">
          {RANGES.map(range => <option key={range.days} value={range.days}>{range.label}</option>)}
        </Select>
      </div>

      <div className="ai-usage-totals">
        <div className="ai-usage-total"><span>Project cost</span><b>{formatCost(project.cost)}</b></div>
        <div className="ai-usage-total"><span>Calls</span><b>{formatNumber(project.calls)}</b></div>
        <div className="ai-usage-total"><span>Calls with unknown cost</span><b>{formatNumber(project.unknownCostCalls)}</b></div>
        <div className="ai-usage-total"><span>Input tokens</span><b>{formatNumber(project.inputTokens)}</b></div>
        <div className="ai-usage-total"><span>Output tokens</span><b>{formatNumber(project.outputTokens)}</b></div>
      </div>

      <section className="ai-usage-section">
        <h2>
          Budgets
          <button className="create-btn" onClick={() => openForm(null)}>
            <Icon name="add" size={18} />
            <span>Create Budget</span>
          </button>
        </h2>
        <div className="mv-table-card">
          <div className="mv-table-scroll">
            <table className="mv-table">
              <thead>
                <tr>
                  <th>Budget</th>
                  <th>Covers</th>
                  <th>Spent</th>
                  <th>Action</th>
                  <th className="mv-table-actions">Actions</th>
                </tr>
              </thead>
              <tbody>
                {budgets.length === 0 && <tr><td colSpan={5}>No budgets.</td></tr>}
                {budgets.map(budget => (
                  <tr key={budget.id} className="mv-table-row is-clickable" onClick={() => openForm(budget)}>
                    <td>
                      <span className="mv-table-primary">{budget.name}</span>
                      <span className="mv-table-muted">{PERIODS[budget.period]}{budget.isEnabled ? '' : ' · disabled'}</span>
                    </td>
                    <td>{budget.workflowId ? (budget.workflowName || 'Deleted workflow') : 'Whole project'}</td>
                    <td className={`ai-usage-number${budget.spent >= budget.limit ? ' ai-usage-over' : ''}`}>
                      {formatCost(budget.spent)} of {formatCost(budget.limit)}
                      {budget.unknownCostCalls > 0 && <span className="mv-table-muted">{formatNumber(budget.unknownCostCalls)} calls unknown</span>}
                    </td>
                    <td>{ACTIONS[budget.action]}</td>
                    <td className="mv-table-actions">
                      <TableActions>
                        <ActionButton intent="edit" icon="edit" title="Edit" onClick={() => openForm(budget)} />
                        <ActionButton intent="danger" icon="delete" title="Delete" onClick={() => handleDelete(budget)} />
                      </TableActions>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      </section>

      <UsageTable title="By connection" rows={summary?.connections || []} keyOf={row => `${row.id || 'config'}-${row.name}`} empty="No AI calls in this time."
        nameOf={row => (
          <>
            <span className="mv-table-primary">{row.name || 'Unknown'}</span>
            {!row.id && <span className="mv-table-muted">Worker configuration</span>}
          </>
        )} />

      <UsageTable title="By workflow" rows={summary?.workflows || []} keyOf={row => row.id} empty="No AI calls from workflows in this time."
        nameOf={row => (row.name ? <Link to={`/workflows/${row.id}`}>{row.name}</Link> : 'Deleted workflow')} />

      <UsageTable title="Latest workflow runs" rows={summary?.runs || []} keyOf={row => row.runId} empty="No AI calls from workflow runs in this time."
        nameOf={row => (
          <>
            <Link to={`/workflows/${row.workflowId}/runs/${row.runId}`}>{row.workflowName || 'Deleted workflow'}</Link>
            <span className="mv-table-muted">{new Date(row.lastCallAt).toLocaleString()}</span>
          </>
        )} />

      {showFormModal && (
        <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) setShowFormModal(false) }}>
          <div className="form-modal">
            <div className="form-modal-header">
              <h2>{editing ? 'Edit AI Budget' : 'Create AI Budget'}</h2>
              <button className="modal-close-btn" onClick={() => setShowFormModal(false)}>
                <Icon name="close" size={20} />
              </button>
            </div>

            <div className="form-modal-body">
              {formError && <div className="form-error"><Icon name="error" size={16} /><span>{formError}</span></div>}

              <div className="form-group">
                <label htmlFor="budgetName">Name *</label>
                <input id="budgetName" type="text" className="form-input" value={formData.name} onChange={(e) => setField('name', e.target.value)} />
              </div>

              <div className="form-group">
                <label htmlFor="budgetWorkflow">Covers</label>
                <Select id="budgetWorkflow" className="form-input" value={formData.workflowId} onChange={(e) => setField('workflowId', e.target.value)}>
                  <option value="">Whole project</option>
                  {workflowOptions.map(workflow => <option key={workflow.id} value={workflow.id}>{workflow.name}</option>)}
                </Select>
              </div>

              <div className="form-group">
                <label htmlFor="budgetLimit">Limit *</label>
                <input id="budgetLimit" type="number" min="0" step="any" className="form-input" value={formData.limit} onChange={(e) => setField('limit', e.target.value)} />
                <span className="field-hint">In the currency the connection prices are in.</span>
              </div>

              <div className="form-group">
                <label htmlFor="budgetPeriod">Period</label>
                <Select id="budgetPeriod" className="form-input" value={formData.period} onChange={(e) => setField('period', Number(e.target.value))}>
                  {Object.entries(PERIODS).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
                </Select>
                <span className="field-hint">Calendar periods in UTC.</span>
              </div>

              <div className="form-group">
                <label htmlFor="budgetAction">When the limit is reached</label>
                <Select id="budgetAction" className="form-input" value={formData.action} onChange={(e) => setField('action', Number(e.target.value))}>
                  <option value={0}>Warn: send an alert</option>
                  <option value={1}>Stop: send an alert and refuse new calls</option>
                </Select>
                <span className="field-hint">
                  {Number(formData.action) === 1
                    ? 'Calls already queued or running go on, so the limit can be exceeded. Calls without known prices are refused.'
                    : 'Calls go on after the alert.'}
                </span>
              </div>

              <div className="form-group">
                <label className="ai-usage-check">
                  <input type="checkbox" checked={formData.isEnabled} onChange={(e) => setField('isEnabled', e.target.checked)} />
                  <span>Enabled</span>
                </label>
              </div>
            </div>

            <div className="form-modal-footer">
              <button className="btn-cancel" onClick={() => setShowFormModal(false)}>Cancel</button>
              <button className="btn-submit" onClick={handleSubmit} disabled={formLoading}>
                {formLoading ? 'Saving...' : (editing ? 'Update Budget' : 'Create Budget')}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  )
}

export default AiUsage
