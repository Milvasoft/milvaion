import { useState, useEffect, useCallback } from 'react'
import { Link } from 'react-router-dom'
import PropTypes from 'prop-types'
import { useTranslation, Trans } from 'react-i18next'
import aiUsageService from '../../services/aiUsageService'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { formatCost, formatNumber } from './aiUsageFormat'
import { formatDateTimeIntl } from '../../i18n/format'
import { ListHeader, ListToolbar, SegmentedFilter } from '../../components/ListPage'
// Shared list-page styling (header, table, form modal) lives in RoleList.css, scoped under .role-list.
import '../UserManagement/RoleList.css'
import './AiUsage.css'

const RANGES = [
  { days: 1, labelKey: 'usage.ranges.last24h' },
  { days: 7, labelKey: 'usage.ranges.last7d' },
  { days: 30, labelKey: 'usage.ranges.last30d' },
  { days: 90, labelKey: 'usage.ranges.last90d' }
]


/** The share of the input tokens that came from the prompt cache, as "(42%)", or nothing. */
const cacheShare = (row) => (row.inputTokens > 0 && row.cacheReadTokens > 0 ? `(${Math.round((row.cacheReadTokens / row.inputTokens) * 100)}%)` : '')

function CostCell({ row }) {
  const { t } = useTranslation('ai')

  return (
    <>
      {formatCost(row.cost)}
      {row.unknownCostCalls > 0 && <span className="mv-table-muted">{t('usage.costUnknown', { unknown: formatNumber(row.unknownCostCalls), calls: formatNumber(row.calls) })}</span>}
    </>
  )
}

CostCell.propTypes = { row: PropTypes.object.isRequired }

function UsageTable({ title, rows, nameOf, keyOf, empty }) {
  const { t } = useTranslation('ai')

  return (
    <section className="ai-usage-section">
      <h2>{title}</h2>
      <div className="mv-table-card">
        <div className="mv-table-scroll">
          <table className="mv-table">
            <thead>
              <tr>
                <th>{t('common:fields.name')}</th>
                <th>{t('usage.columns.calls')}</th>
                <th>{t('usage.columns.inputTokens')}</th>
                <th><InfoTip text={t('usage.cachedHint')} />{t('usage.columns.cachedTokens')}</th>
                <th>{t('usage.columns.outputTokens')}</th>
                <th>{t('usage.columns.cost')}</th>
              </tr>
            </thead>
            <tbody>
              {rows.length === 0 && <tr><td colSpan={6}>{empty}</td></tr>}
              {rows.map(row => (
                <tr key={keyOf(row)} className="mv-table-row">
                  <td>{nameOf(row)}</td>
                  <td className="ai-usage-number">{formatNumber(row.calls)}</td>
                  <td className="ai-usage-number">{formatNumber(row.inputTokens)}</td>
                  <td className="ai-usage-number">{formatNumber(row.cacheReadTokens ?? 0)}<span className="mv-table-muted"> {cacheShare(row)}</span></td>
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
  const { t } = useTranslation('ai')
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
      setError(getApiErrorMessage(err, t('usage.errors.load')))
    } finally {
      setLoading(false)
    }
  }, [days, t])

  useEffect(() => {
    load()
  }, [load])

  if (loading) return <SkeletonTable rows={8} columns={5} />
  if (error) return <div className="error">{error}</div>

  const project = summary?.project || { calls: 0, inputTokens: 0, outputTokens: 0, cacheReadTokens: 0, cacheSaving: 0, cost: 0, unknownCostCalls: 0 }

  return (
    <div className="page role-list ai-usage">
      <ListHeader
        icon="monitoring"
        title={t('usage.title')}
        meta={<>
          <span>{t('usage.totals.projectCost')} <b>{formatCost(project.cost)}</b></span>
          <span>{t('usage.totals.calls')} <b>{formatNumber(project.calls)}</b></span>
        </>}
      />

      <ListToolbar>
        <SegmentedFilter
          label={t('usage.timeRange')}
          value={days}
          onChange={setDays}
          options={RANGES.map(range => ({ value: range.days, label: t(range.labelKey) }))}
        />
      </ListToolbar>

      <div className="ai-usage-totals">
        <div className="ai-usage-total"><span>{t('usage.totals.projectCost')}</span><b>{formatCost(project.cost)}</b></div>
        <div className="ai-usage-total"><span>{t('usage.totals.calls')}</span><b>{formatNumber(project.calls)}</b></div>
        <div className="ai-usage-total"><span>{t('usage.totals.unknownCostCalls')}</span><b>{formatNumber(project.unknownCostCalls)}</b></div>
        <div className="ai-usage-total"><span>{t('usage.totals.inputTokens')}</span><b>{formatNumber(project.inputTokens)}</b></div>
        <div className="ai-usage-total"><span>{t('usage.totals.outputTokens')}</span><b>{formatNumber(project.outputTokens)}</b></div>
        <div className="ai-usage-total"><span><InfoTip text={t('usage.cachedHint')} />{t('usage.totals.cachedTokens')}</span><b>{formatNumber(project.cacheReadTokens ?? 0)} <small>{cacheShare(project)}</small></b></div>
        <div className="ai-usage-total"><span><InfoTip text={t('usage.savingHint')} />{t('usage.totals.cacheSaving')}</span><b>{formatCost(project.cacheSaving ?? 0)}</b></div>
      </div>

      {project.unknownCostCalls > 0 && (
        <p className="ai-usage-budgets-link">
          <Icon name="info" size={18} />
          <span><Trans t={t} i18nKey="usage.pricesLink" components={{ navlink: <Link to="/settings/ai-connections" /> }} /></span>
        </p>
      )}

      <p className="ai-usage-budgets-link">
        <Icon name="savings" size={18} />
        <span><Trans t={t} i18nKey="usage.budgetsLink" components={{ navlink: <Link to="/settings/ai-budgets" /> }} /></span>
      </p>

      <UsageTable title={t('usage.byConnection')} rows={summary?.connections || []} keyOf={row => `${row.id || 'config'}-${row.name}`} empty={t('usage.emptyConnections')}
        nameOf={row => (
          <>
            <span className="mv-table-primary">{row.name || t('common:state.unknown')}</span>
            {!row.id && <span className="mv-table-muted">{t('usage.workerConfiguration')}</span>}
          </>
        )} />

      <UsageTable title={t('usage.byWorkflow')} rows={summary?.workflows || []} keyOf={row => row.id} empty={t('usage.emptyWorkflows')}
        nameOf={row => (row.name ? <Link to={`/workflows/${row.id}`}>{row.name}</Link> : t('usage.deletedWorkflow'))} />

      <UsageTable title={t('usage.latestRuns')} rows={summary?.runs || []} keyOf={row => row.runId} empty={t('usage.emptyRuns')}
        nameOf={row => (
          <>
            <Link to={`/workflows/${row.workflowId}/runs/${row.runId}`}>{row.workflowName || t('usage.deletedWorkflow')}</Link>
            <span className="mv-table-muted">{formatDateTimeIntl(row.lastCallAt)}</span>
          </>
        )} />

    </div>
  )
}

export default AiUsage
