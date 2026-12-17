import { useId } from 'react'
import { useTranslation } from 'react-i18next'
import { AreaChart, Area, XAxis, YAxis, CartesianGrid, Tooltip, Legend, ResponsiveContainer, ReferenceLine } from 'recharts'
import ReportShell from './ReportShell'
import { ReportKpis, ReportPanel } from './ReportKit'
import { CHART, TONE_COLOR } from './reportTheme'
import { chartTime, num, pctMax, pct } from './reportFormat'

function FailureRateBody({ data }) {
  const { t } = useTranslation('reports')
  const gradientId = useId().replace(/:/g, '')

  const chartData = data.DataPoints.map(point => ({
    time: chartTime(point.Timestamp),
    failureRate: Number(point.Value.toFixed(2)),
  }))

  const threshold = data.ThresholdPercentage
  const maxRate = Math.max(...chartData.map(d => d.failureRate))
  const avgRate = chartData.reduce((sum, d) => sum + d.failureRate, 0) / chartData.length
  const aboveCount = chartData.filter(d => d.failureRate > threshold).length

  return (
    <>
      <ReportKpis
        items={[
          { key: 'avg', icon: 'functions', label: t('failureRate.avgRate'), value: pct(avgRate, 2), tone: avgRate > threshold ? 'bad' : 'warn' },
          { key: 'peak', icon: 'arrow_upward', label: t('failureRate.peakRate'), value: pct(maxRate, 2), tone: maxRate > threshold ? 'bad' : 'warn' },
          { key: 'threshold', icon: 'flag', label: t('failureRate.threshold'), value: pctMax(threshold), tone: 'idle', sub: t('failureRate.aboveThreshold', { count: aboveCount }) },
          { key: 'points', icon: 'timeline', label: t('failureRate.dataPoints'), value: num(chartData.length), tone: 'run' },
        ]}
      />

      <ReportPanel icon="show_chart" title={t('failureRate.chart')} meta={num(chartData.length)}>
        <ResponsiveContainer width="100%" height={320}>
          <AreaChart data={chartData} margin={CHART.margin}>
            <defs>
              <linearGradient id={gradientId} x1="0" y1="0" x2="0" y2="1">
                <stop offset="0%" stopColor={TONE_COLOR.bad} stopOpacity={0.28} />
                <stop offset="100%" stopColor={TONE_COLOR.bad} stopOpacity={0.02} />
              </linearGradient>
            </defs>
            <CartesianGrid {...CHART.grid} />
            <XAxis dataKey="time" {...CHART.axis} minTickGap={32} />
            <YAxis {...CHART.axis} width={48} tickFormatter={(value) => pctMax(value, 0)} />
            <Tooltip {...CHART.tooltip} formatter={(value) => [pctMax(value), t('failureRate.series')]} />
            <Legend {...CHART.legend} />
            <ReferenceLine
              y={threshold}
              stroke={TONE_COLOR.warn}
              strokeDasharray="5 5"
              label={{ value: t('failureRate.threshold'), position: 'insideTopRight', fill: TONE_COLOR.warn, fontSize: 11 }}
            />
            <Area
              type="monotone"
              dataKey="failureRate"
              stroke={TONE_COLOR.bad}
              strokeWidth={2}
              fill={`url(#${gradientId})`}
              dot={false}
              activeDot={{ r: 5 }}
              name={t('failureRate.axis')}
            />
          </AreaChart>
        </ResponsiveContainer>
      </ReportPanel>
    </>
  )
}

function FailureRateTrendReport() {
  const { t } = useTranslation('reports')

  return (
    <ReportShell metricType="FailureRateTrend" icon="trending_down" tone="bad" description={t('types.FailureRateTrend.summary')}>
      {(data) => <FailureRateBody data={data} />}
    </ReportShell>
  )
}

export default FailureRateTrendReport
