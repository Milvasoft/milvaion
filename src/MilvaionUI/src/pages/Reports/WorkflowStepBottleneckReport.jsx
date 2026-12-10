import { useState } from 'react'
import { Link } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import { BarChart, Bar, XAxis, YAxis, CartesianGrid, Tooltip, Legend, ResponsiveContainer } from 'recharts'
import Icon from '../../components/Icon'
import Select from '../../components/Select'
import ReportShell from './ReportShell'
import { ReportKpis, ReportPanel, Meter } from './ReportKit'
import { CHART, TONE_COLOR } from './reportTheme'
import { num, secs } from './reportFormat'

const shorten = (name, max = 26) => (name.length > max ? name.substring(0, max - 1) + '…' : name)

function StepBottleneckBody({ data }) {
  const { t } = useTranslation('reports')
  const [selectedWorkflow, setSelectedWorkflow] = useState(null)

  const workflows = data.Workflows

  if (workflows.length === 0) {
    return (
      <div className="rp-empty">
        <Icon name="inbox" size={36} />
        <h3>{t('bottleneck.noData')}</h3>
      </div>
    )
  }

  const activeWorkflow = workflows.find(w => w.WorkflowId === selectedWorkflow) ?? workflows[0]

  const steps = (activeWorkflow.Steps || []).map((step, i) => ({
    key: `${step.StepName}-${i}`,
    stepName: shorten(step.StepName),
    fullStepName: step.StepName,
    avgDuration: Number((step.AvgDurationMs / 1000).toFixed(2)),
    maxDuration: Number((step.MaxDurationMs / 1000).toFixed(2)),
    executions: step.ExecutionCount,
    failures: step.FailureCount,
    skipped: step.SkippedCount,
    retries: step.RetryCount,
  }))

  const bottleneck = steps.reduce((slowest, s) => (!slowest || s.avgDuration > slowest.avgDuration ? s : slowest), null)
  const slowestAvg = bottleneck?.avgDuration || 0
  const totalFailures = steps.reduce((sum, s) => sum + s.failures, 0)
  const totalRetries = steps.reduce((sum, s) => sum + s.retries, 0)
  const ranked = [...steps].sort((a, b) => b.avgDuration - a.avgDuration)

  const workflowLink = activeWorkflow.WorkflowId
    ? <Link to={`/workflows/${activeWorkflow.WorkflowId}`} style={{ color: 'inherit' }}>{activeWorkflow.WorkflowName}</Link>
    : activeWorkflow.WorkflowName

  return (
    <>
      {workflows.length > 1 && (
        <div className="rp-toolbar">
          <span style={{ display: 'inline-flex', alignItems: 'center', gap: 6, fontSize: '.78rem', color: 'var(--text-secondary)' }}>
            <Icon name="account_tree" size={16} />
            {t('bottleneck.workflow')}
          </span>
          <Select
            value={activeWorkflow.WorkflowId || ''}
            onChange={(e) => setSelectedWorkflow(e.target.value)}
            aria-label={t('bottleneck.workflow')}
            style={{ minWidth: 260 }}
          >
            {workflows.map(wf => (
              <option key={wf.WorkflowId} value={wf.WorkflowId}>{wf.WorkflowName}</option>
            ))}
          </Select>
        </div>
      )}

      <ReportKpis
        items={[
          {
            key: 'bottleneck',
            icon: 'hourglass_top',
            label: t('bottleneck.bottleneckStep'),
            value: bottleneck?.fullStepName || t('na'),
            title: bottleneck?.fullStepName,
            sub: bottleneck ? t('stats.average', { value: secs(bottleneck.avgDuration) }) : undefined,
            tone: 'bad',
          },
          { key: 'steps', icon: 'format_list_numbered', label: t('bottleneck.totalSteps'), value: num(steps.length), tone: 'run' },
          { key: 'failures', icon: 'error', label: t('bottleneck.totalFailures'), value: num(totalFailures), tone: totalFailures > 0 ? 'bad' : 'good' },
          { key: 'retries', icon: 'replay', label: t('bottleneck.totalRetries'), value: num(totalRetries), tone: totalRetries > 0 ? 'warn' : 'idle' },
        ]}
      />

      <ReportPanel icon="bar_chart" title={t('bottleneck.panels.chart')} meta={workflowLink}>
        <ResponsiveContainer width="100%" height={Math.max(320, steps.length * 44)}>
          <BarChart data={steps} layout="vertical" margin={CHART.margin} barGap={2} barCategoryGap="22%">
            <CartesianGrid {...CHART.grid} vertical horizontal={false} />
            <XAxis {...CHART.axis} type="number" tickFormatter={num} />
            <YAxis {...CHART.axis} type="category" dataKey="key" tickFormatter={(key) => steps.find(s => s.key === key)?.stepName ?? key} width={180} />
            <Tooltip
              {...CHART.tooltip}
              formatter={(value, name) => [secs(value), name]}
              labelFormatter={(key) => {
                const item = steps.find(s => s.key === key)
                return item ? t('bottleneck.tooltipLabel', { name: item.fullStepName, runs: num(item.executions), failures: num(item.failures), retries: num(item.retries) }) : key
              }}
            />
            <Legend {...CHART.legend} />
            <Bar dataKey="avgDuration" fill={TONE_COLOR.accent} name={t('bottleneck.avgSeries')} radius={[0, 4, 4, 0]} maxBarSize={18} />
            <Bar dataKey="maxDuration" fill={TONE_COLOR.bad} fillOpacity={0.45} name={t('bottleneck.maxSeries')} radius={[0, 4, 4, 0]} maxBarSize={18} />
          </BarChart>
        </ResponsiveContainer>
      </ReportPanel>

      <ReportPanel icon="format_list_numbered" title={t('bottleneck.panels.table')} meta={num(steps.length)} flush>
        <div className="rp-table-wrap">
          <table className="rp-table">
            <thead>
              <tr>
                <th />
                <th>{t('bottleneck.columns.step')}</th>
                <th className="is-num">{t('bottleneck.columns.runs')}</th>
                <th className="is-num">{t('bottleneck.columns.avg')}</th>
                <th style={{ width: 140 }} />
                <th className="is-num">{t('bottleneck.columns.max')}</th>
                <th className="is-num">{t('bottleneck.columns.failures')}</th>
                <th className="is-num">{t('bottleneck.columns.skipped')}</th>
                <th className="is-num">{t('bottleneck.columns.retries')}</th>
              </tr>
            </thead>
            <tbody>
              {ranked.map((step, i) => {
                const share = slowestAvg > 0 ? (step.avgDuration / slowestAvg) * 100 : 0
                const tone = share >= 80 ? 'bad' : share >= 50 ? 'warn' : 'accent'

                return (
                  <tr key={step.key}>
                    <td><span className="rp-rank">{num(i + 1)}</span></td>
                    <td className="is-name" title={step.fullStepName}>{step.fullStepName}</td>
                    <td className="is-num">{num(step.executions)}</td>
                    <td className="is-num">{secs(step.avgDuration)}</td>
                    <td><Meter value={share} tone={tone} /></td>
                    <td className="is-num is-muted">{secs(step.maxDuration)}</td>
                    <td className="is-num">
                      {step.failures > 0 ? <span className="rp-pill is-bad">{num(step.failures)}</span> : <span className="is-muted">{num(0)}</span>}
                    </td>
                    <td className="is-num is-muted">{num(step.skipped)}</td>
                    <td className="is-num">
                      {step.retries > 0 ? <span className="rp-pill is-warn">{num(step.retries)}</span> : <span className="is-muted">{num(0)}</span>}
                    </td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        </div>
      </ReportPanel>
    </>
  )
}

function WorkflowStepBottleneckReport() {
  const { t } = useTranslation('reports')

  return (
    <ReportShell metricType="WorkflowStepBottleneck" icon="troubleshoot" tone="warn" description={t('types.WorkflowStepBottleneck.summary')}>
      {(data, report) => <StepBottleneckBody key={report.id} data={data} />}
    </ReportShell>
  )
}

export default WorkflowStepBottleneckReport
