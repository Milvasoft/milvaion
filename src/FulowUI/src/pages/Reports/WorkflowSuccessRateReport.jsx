import { useState } from 'react'
import { Link } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'
import { ListSearch } from '../../components/ListPage'
import ReportShell from './ReportShell'
import { ReportKpis, Meter } from './ReportKit'
import { successTone, TONE_COLOR } from './reportTheme'
import { num, pct, secs } from './reportFormat'

/** Completed and partially completed runs count as successful. */
const successRate = (wf) => (wf.TotalRuns > 0 ? (wf.CompletedCount + wf.PartialCount) * 100 / wf.TotalRuns : 0)

function WorkflowSuccessBody({ data }) {
  const { t } = useTranslation('reports')
  const [searchQuery, setSearchQuery] = useState('')
  const [activeFilter, setActiveFilter] = useState(null) // null | 'healthy' | 'warning' | 'critical'

  const workflows = data.Workflows.map(wf => ({ ...wf, rate: successRate(wf) }))
  const healthyCount = workflows.filter(w => w.rate >= 95).length
  const warningCount = workflows.filter(w => w.rate >= 80 && w.rate < 95).length
  const criticalCount = workflows.filter(w => w.rate < 80).length

  const healthLabel = (rate) => {
    if (rate >= 95) return t('workflowSuccess.labels.healthy')
    if (rate >= 80) return t('workflowSuccess.labels.warning')
    return t('workflowSuccess.labels.critical')
  }

  const filtered = workflows
    .filter(wf => {
      if (searchQuery && !wf.WorkflowName.toLowerCase().includes(searchQuery.toLowerCase())) return false
      if (activeFilter === 'healthy' && wf.rate < 95) return false
      if (activeFilter === 'warning' && (wf.rate < 80 || wf.rate >= 95)) return false
      if (activeFilter === 'critical' && wf.rate >= 80) return false
      return true
    })
    .sort((a, b) => a.rate - b.rate)

  const toggle = (key) => setActiveFilter(current => (current === key ? null : key))

  return (
    <>
      <ReportKpis
        items={[
          { key: 'all', icon: 'account_tree', label: t('workflowSuccess.cards.all'), value: num(workflows.length), tone: 'accent', onClick: () => setActiveFilter(null), active: activeFilter === null },
          { key: 'healthy', icon: 'check_circle', label: t('workflowSuccess.cards.healthy'), value: num(healthyCount), tone: 'good', onClick: () => toggle('healthy'), active: activeFilter === 'healthy' },
          { key: 'warning', icon: 'warning', label: t('workflowSuccess.cards.warning'), value: num(warningCount), tone: 'warn', onClick: () => toggle('warning'), active: activeFilter === 'warning' },
          { key: 'critical', icon: 'error', label: t('workflowSuccess.cards.critical'), value: num(criticalCount), tone: 'bad', onClick: () => toggle('critical'), active: activeFilter === 'critical' },
        ]}
      />

      <div className="rp-toolbar">
        <ListSearch value={searchQuery} onChange={setSearchQuery} placeholder={t('workflowSuccess.search')} />
      </div>

      {filtered.length === 0 ? (
        <div className="rp-empty">
          <Icon name="filter_list_off" size={36} />
          <h3>{t('workflowSuccess.noMatch')}</h3>
          <p>{t('workflowSuccess.noMatchHint')}</p>
        </div>
      ) : (
        <div className="rp-cards">
          {filtered.map(wf => {
            const tone = successTone(wf.rate)

            return (
              <article key={wf.WorkflowId} className="rp-card">
                <div className="rp-card-h">
                  <h4 title={wf.WorkflowName}>
                    {wf.WorkflowId ? <Link to={`/workflows/${wf.WorkflowId}`}>{wf.WorkflowName}</Link> : wf.WorkflowName}
                  </h4>
                  <span className={`rp-pill is-${tone}`}>{healthLabel(wf.rate)}</span>
                </div>
                <div className="rp-card-score">
                  <strong style={{ color: TONE_COLOR[tone] }}>{pct(wf.rate, 1)}</strong>
                  <span>{t('workflowSuccess.successRate')}</span>
                  <span
                    style={{ marginLeft: 'auto', display: 'inline-flex', alignItems: 'center', gap: 4 }}
                    title={t('workflowSuccess.stats.avgDuration')}
                  >
                    <Icon name="timer" size={14} />
                    {secs(wf.AvgDurationMs / 1000, 1)}
                  </span>
                </div>
                <Meter value={wf.rate} tone={tone} />
                <dl className="rp-card-stats">
                  <div><dt>{t('workflowSuccess.stats.completed')}</dt><dd style={{ color: 'var(--success-color)' }}>{num(wf.CompletedCount)}</dd></div>
                  <div><dt>{t('workflowSuccess.stats.partial')}</dt><dd style={wf.PartialCount > 0 ? { color: 'var(--warning-color)' } : undefined}>{num(wf.PartialCount)}</dd></div>
                  <div><dt>{t('workflowSuccess.stats.failed')}</dt><dd style={wf.FailedCount > 0 ? { color: 'var(--error-color)' } : undefined}>{num(wf.FailedCount)}</dd></div>
                </dl>
              </article>
            )
          })}
        </div>
      )}
    </>
  )
}

function WorkflowSuccessRateReport() {
  const { t } = useTranslation('reports')

  return (
    <ReportShell metricType="WorkflowSuccessRate" icon="account_tree" tone="good" description={t('types.WorkflowSuccessRate.summary')}>
      {(data) => <WorkflowSuccessBody data={data} />}
    </ReportShell>
  )
}

export default WorkflowSuccessRateReport
