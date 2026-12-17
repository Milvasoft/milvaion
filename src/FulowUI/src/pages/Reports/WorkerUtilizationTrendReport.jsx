import { useId } from 'react'
import { useTranslation } from 'react-i18next'
import { AreaChart, Area, XAxis, YAxis, CartesianGrid, Tooltip, Legend, ResponsiveContainer } from 'recharts'
import ReportShell from './ReportShell'
import { ReportKpis, ReportPanel, Meter } from './ReportKit'
import { CHART, SERIES_COLORS } from './reportTheme'
import { chartTime, num, pct, pctMax } from './reportFormat'

/** The tone of a utilization rate: idle and saturated workers both stand out. */
const utilizationTone = (rate) => (rate >= 90 ? 'bad' : rate >= 70 ? 'warn' : rate >= 10 ? 'good' : 'idle')

function WorkerUtilizationBody({ data }) {
  const { t } = useTranslation('reports')
  const gradientPrefix = useId().replace(/:/g, '')

  const chartData = data.DataPoints.map(point => ({
    time: chartTime(point.Timestamp),
    ...point.WorkerUtilization,
  }))

  const workerIds = [...new Set(data.DataPoints.flatMap(point => Object.keys(point.WorkerUtilization || {})))]

  const workers = workerIds
    .map((workerId, index) => {
      const values = data.DataPoints
        .map(point => point.WorkerUtilization?.[workerId])
        .filter(value => typeof value === 'number')
      const avg = values.length > 0 ? values.reduce((sum, v) => sum + v, 0) / values.length : 0
      const peak = values.length > 0 ? Math.max(...values) : 0

      return { workerId, avg, peak, color: SERIES_COLORS[index % SERIES_COLORS.length] }
    })
    .sort((a, b) => b.avg - a.avg)

  const overallAvg = workers.length > 0 ? workers.reduce((sum, w) => sum + w.avg, 0) / workers.length : 0
  const busiest = workers.reduce((top, w) => (!top || w.peak > top.peak ? w : top), null)
  const colorOf = Object.fromEntries(workers.map(w => [w.workerId, w.color]))
  const gradientOf = (workerId) => `${gradientPrefix}-${workerIds.indexOf(workerId)}`

  return (
    <>
      <ReportKpis
        items={[
          { key: 'workers', icon: 'dns', label: t('utilization.workersTracked'), value: num(workerIds.length), tone: 'accent' },
          { key: 'avg', icon: 'monitoring', label: t('utilization.avg'), value: pct(overallAvg, 1), tone: utilizationTone(overallAvg) },
          { key: 'peak', icon: 'arrow_upward', label: t('utilization.peak'), value: pct(busiest?.peak ?? 0, 1), tone: utilizationTone(busiest?.peak ?? 0), sub: busiest?.workerId, title: busiest?.workerId },
          { key: 'points', icon: 'schedule', label: t('stats.timePoints'), value: num(chartData.length), tone: 'idle' },
        ]}
      />

      <ReportPanel icon="area_chart" title={t('utilization.chart')} meta={num(chartData.length)}>
        <ResponsiveContainer width="100%" height={320}>
          <AreaChart data={chartData} margin={CHART.margin}>
            <defs>
              {workerIds.map(workerId => (
                <linearGradient key={workerId} id={gradientOf(workerId)} x1="0" y1="0" x2="0" y2="1">
                  <stop offset="0%" stopColor={colorOf[workerId]} stopOpacity={0.22} />
                  <stop offset="100%" stopColor={colorOf[workerId]} stopOpacity={0.01} />
                </linearGradient>
              ))}
            </defs>
            <CartesianGrid {...CHART.grid} />
            <XAxis dataKey="time" {...CHART.axis} minTickGap={32} />
            <YAxis
              {...CHART.axis}
              width={48}
              tickFormatter={(value) => pctMax(value, 0)}
              domain={[0, (dataMax) => Math.max(100, Math.ceil(dataMax))]}
            />
            <Tooltip {...CHART.tooltip} formatter={(value, name) => [pct(value, 2), name]} />
            <Legend {...CHART.legend} />
            {workerIds.map(workerId => (
              <Area
                key={workerId}
                type="monotone"
                dataKey={workerId}
                stroke={colorOf[workerId]}
                strokeWidth={2}
                fill={`url(#${gradientOf(workerId)})`}
                dot={false}
                activeDot={{ r: 4 }}
                connectNulls
                name={workerId}
              />
            ))}
          </AreaChart>
        </ResponsiveContainer>
      </ReportPanel>

      <ReportPanel icon="format_list_numbered" title={t('utilization.table')} meta={num(workers.length)} flush>
        <div className="rp-table-wrap">
          <table className="rp-table">
            <thead>
              <tr>
                <th>#</th>
                <th>{t('utilization.worker')}</th>
                <th>{t('utilization.avg')}</th>
                <th className="is-num">{t('utilization.peak')}</th>
              </tr>
            </thead>
            <tbody>
              {workers.map((worker, index) => {
                const tone = utilizationTone(worker.avg)

                return (
                  <tr key={worker.workerId}>
                    <td><span className="rp-rank">{num(index + 1)}</span></td>
                    <td className="is-name" title={worker.workerId}>
                      <span style={{ display: 'inline-block', width: 8, height: 8, borderRadius: '50%', background: worker.color, marginRight: 8 }} />
                      {worker.workerId}
                    </td>
                    <td style={{ minWidth: 200 }}>
                      <div style={{ display: 'flex', alignItems: 'center', gap: 10 }}>
                        <Meter value={worker.avg} tone={tone} />
                        <span className={`rp-pill is-${tone}`}>{pct(worker.avg, 1)}</span>
                      </div>
                    </td>
                    <td className="is-num">{pct(worker.peak, 1)}</td>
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

function WorkerUtilizationTrendReport() {
  const { t } = useTranslation('reports')

  return (
    <ReportShell metricType="WorkerUtilizationTrend" icon="timeline" tone="accent" description={t('utilization.description')}>
      {(data) => <WorkerUtilizationBody data={data} />}
    </ReportShell>
  )
}

export default WorkerUtilizationTrendReport
