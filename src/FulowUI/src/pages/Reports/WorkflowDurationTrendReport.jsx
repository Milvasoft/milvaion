import { useTranslation } from 'react-i18next'
import { AreaChart, Area, XAxis, YAxis, CartesianGrid, Tooltip, Legend, ResponsiveContainer } from 'recharts'
import ReportShell from './ReportShell'
import { ReportKpis, ReportPanel, Meter } from './ReportKit'
import { CHART, SERIES_COLORS } from './reportTheme'
import { chartTime, num, secs } from './reportFormat'

const colorOf = (i) => SERIES_COLORS[i % SERIES_COLORS.length]

function DurationTrendBody({ data }) {
  const { t } = useTranslation('reports')

  const workflowNames = [...new Set(data.DataPoints.flatMap(dp => Object.keys(dp.WorkflowAvgDurationMs)))]

  const chartData = data.DataPoints.map(dp => {
    const point = { time: chartTime(dp.Timestamp) }
    workflowNames.forEach(name => {
      point[name] = dp.WorkflowAvgDurationMs[name]
        ? Number((dp.WorkflowAvgDurationMs[name] / 1000).toFixed(2))
        : null
    })
    return point
  })

  const summary = workflowNames
    .map((name, i) => {
      const values = chartData.map(p => p[name]).filter(v => v != null)
      return {
        name,
        color: colorOf(i),
        points: values.length,
        avg: values.length ? values.reduce((sum, v) => sum + v, 0) / values.length : 0,
        peak: values.length ? Math.max(...values) : 0,
      }
    })
    .sort((a, b) => b.avg - a.avg)

  const allValues = chartData.flatMap(p => workflowNames.map(name => p[name]).filter(v => v != null))
  const overallAvg = allValues.length ? allValues.reduce((sum, v) => sum + v, 0) / allValues.length : 0
  const slowest = summary[0]
  const slowestAvg = slowest?.avg || 0

  return (
    <>
      <ReportKpis
        items={[
          { key: 'tracked', icon: 'account_tree', label: t('durationTrend.workflowsTracked'), value: num(workflowNames.length), tone: 'accent' },
          { key: 'points', icon: 'schedule', label: t('stats.timePoints'), value: num(chartData.length), tone: 'run' },
          { key: 'avg', icon: 'timer', label: t('durationTrend.avgDuration'), value: secs(overallAvg, 2), tone: 'idle' },
          {
            key: 'slowest',
            icon: 'hourglass_top',
            label: t('durationTrend.slowest'),
            value: slowest?.name || t('na'),
            title: slowest?.name,
            sub: slowest ? t('stats.average', { value: secs(slowest.avg, 2) }) : undefined,
            tone: 'warn',
          },
        ]}
      />

      <ReportPanel icon="timeline" title={t('durationTrend.panels.chart')} meta={t('axis.durationSeconds')}>
        <ResponsiveContainer width="100%" height={320}>
          <AreaChart data={chartData} margin={CHART.margin}>
            <defs>
              {workflowNames.map((name, i) => (
                <linearGradient key={name} id={`wdt-fill-${i}`} x1="0" y1="0" x2="0" y2="1">
                  <stop offset="0%" stopColor={colorOf(i)} stopOpacity={0.22} />
                  <stop offset="100%" stopColor={colorOf(i)} stopOpacity={0} />
                </linearGradient>
              ))}
            </defs>
            <CartesianGrid {...CHART.grid} />
            <XAxis {...CHART.axis} dataKey="time" minTickGap={28} />
            <YAxis {...CHART.axis} tickFormatter={num} width={52} />
            <Tooltip
              {...CHART.tooltip}
              cursor={{ stroke: 'var(--border-color)' }}
              formatter={(value, name) => [value != null ? secs(value) : t('na'), name]}
            />
            <Legend {...CHART.legend} />
            {workflowNames.map((name, i) => (
              <Area
                key={name}
                type="monotone"
                dataKey={name}
                stroke={colorOf(i)}
                strokeWidth={2}
                fill={`url(#wdt-fill-${i})`}
                dot={false}
                activeDot={{ r: 4 }}
                connectNulls
              />
            ))}
          </AreaChart>
        </ResponsiveContainer>
      </ReportPanel>

      <ReportPanel icon="leaderboard" title={t('durationTrend.panels.table')} meta={num(summary.length)} flush>
        <div className="rp-table-wrap">
          <table className="rp-table">
            <thead>
              <tr>
                <th />
                <th>{t('durationTrend.columns.workflow')}</th>
                <th className="is-num">{t('durationTrend.columns.avg')}</th>
                <th style={{ width: 160 }} />
                <th className="is-num">{t('durationTrend.columns.peak')}</th>
                <th className="is-num">{t('durationTrend.columns.points')}</th>
              </tr>
            </thead>
            <tbody>
              {summary.map((wf, i) => (
                <tr key={wf.name}>
                  <td><span className="rp-rank">{num(i + 1)}</span></td>
                  <td className="is-name" title={wf.name}>
                    <span style={{ display: 'inline-block', width: 8, height: 8, borderRadius: '50%', background: wf.color, marginRight: 8 }} />
                    {wf.name}
                  </td>
                  <td className="is-num">{secs(wf.avg, 2)}</td>
                  <td><Meter value={slowestAvg > 0 ? (wf.avg / slowestAvg) * 100 : 0} tone={i === 0 ? 'warn' : 'accent'} /></td>
                  <td className="is-num is-muted">{secs(wf.peak, 2)}</td>
                  <td className="is-num is-muted">{num(wf.points)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </ReportPanel>
    </>
  )
}

function WorkflowDurationTrendReport() {
  const { t } = useTranslation('reports')

  return (
    <ReportShell metricType="WorkflowDurationTrend" icon="timeline" tone="run" description={t('types.WorkflowDurationTrend.summary')}>
      {(data) => <DurationTrendBody data={data} />}
    </ReportShell>
  )
}

export default WorkflowDurationTrendReport
