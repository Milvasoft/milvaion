import { useState, useEffect, useCallback } from 'react'
import { Link } from 'react-router-dom'
import PropTypes from 'prop-types'
import aiUsageService from '../../services/aiUsageService'
import Icon from '../../components/Icon'
import Select from '../../components/Select'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { formatCost, formatNumber } from './aiUsageFormat'
// Shared list-page styling (header, table, form modal) lives in RoleList.css, scoped under .role-list.
import '../UserManagement/RoleList.css'
import './AiUsage.css'

const RANGES = [
  { days: 1, label: 'Last 24 hours' },
  { days: 7, label: 'Last 7 days' },
  { days: 30, label: 'Last 30 days' },
  { days: 90, label: 'Last 90 days' }
]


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
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)

  const load = useCallback(async () => {
    try {
      setError(null)

      const to = new Date()
      const from = new Date(to.getTime() - days * 24 * 60 * 60 * 1000)
      const usage = await aiUsageService.getSummary({ from: from.toISOString(), to: to.toISOString() })

      setSummary(usage?.data || null)
    } catch (err) {
      setError(getApiErrorMessage(err, 'Failed to load AI usage'))
    } finally {
      setLoading(false)
    }
  }, [days])

  useEffect(() => {
    load()
  }, [load])

  if (loading) return <SkeletonTable rows={8} columns={5} />
  if (error) return <div className="error">{error}</div>

  const project = summary?.project || { calls: 0, inputTokens: 0, outputTokens: 0, cost: 0, unknownCostCalls: 0 }

  return (
    <div className="page role-list ai-usage">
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

      <p className="ai-usage-budgets-link">
        <Icon name="savings" size={18} />
        <span>Spending limits are set under <Link to="/settings/ai-budgets">Settings → AI budgets</Link>.</span>
      </p>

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

    </div>
  )
}

export default AiUsage
