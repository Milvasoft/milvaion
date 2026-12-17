import { useState } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import { ScatterChart, Scatter, XAxis, YAxis, CartesianGrid, Tooltip, ResponsiveContainer, ReferenceLine, ZAxis } from 'recharts'
import Pagination from '../../components/Pagination'
import { formatDateTime } from '../../utils/dateUtils'
import ReportShell from './ReportShell'
import { ReportKpis, ReportPanel, Meter } from './ReportKit'
import { CHART, TONE_COLOR } from './reportTheme'
import { num, secs } from './reportFormat'

const PAGE_SIZE = 15

/** On time under 10 seconds, late under a minute, otherwise off schedule. */
const deviationTone = (seconds) => {
  const abs = Math.abs(seconds)
  return abs < 10 ? 'good' : abs < 60 ? 'warn' : 'bad'
}

const signedSecs = (seconds, digits) => (seconds > 0 ? '+' : '') + secs(seconds, digits)

function CronScheduleBody({ data }) {
  const { t } = useTranslation('reports')
  const navigate = useNavigate()
  const [currentPage, setCurrentPage] = useState(1)

  const jobs = data.Jobs
  const chartData = jobs.map((job, index) => ({
    jobName: job.JobName,
    deviationSeconds: job.DeviationSeconds,
    index,
  }))

  const absolute = chartData.map(d => Math.abs(d.deviationSeconds))
  const avgDeviation = absolute.reduce((sum, v) => sum + v, 0) / chartData.length
  const maxDeviation = Math.max(...absolute)
  const onTimeJobs = absolute.filter(v => v < 10).length
  const pageRows = jobs.slice((currentPage - 1) * PAGE_SIZE, currentPage * PAGE_SIZE)

  return (
    <>
      <ReportKpis
        items={[
          { key: 'total', icon: 'work', label: t('stats.totalJobsAnalyzed'), value: num(jobs.length), tone: 'accent' },
          { key: 'avg', icon: 'timer', label: t('cron.avgDeviation'), value: secs(avgDeviation, 1), tone: deviationTone(avgDeviation) },
          { key: 'max', icon: 'running_with_errors', label: t('cron.maxDeviation'), value: secs(maxDeviation, 1), tone: deviationTone(maxDeviation) },
          { key: 'onTime', icon: 'check_circle', label: t('cron.onTimeJobs'), value: `${num(onTimeJobs)} / ${num(jobs.length)}`, tone: 'good' },
        ]}
      />

      <ReportPanel icon="scatter_plot" title={t('cron.panels.chart')} meta={num(jobs.length)}>
        <ResponsiveContainer width="100%" height={320}>
          <ScatterChart margin={CHART.margin}>
            <CartesianGrid {...CHART.grid} />
            <XAxis
              {...CHART.axis}
              type="number"
              dataKey="index"
              name={t('cron.chart.jobIndex')}
              tickFormatter={num}
              allowDecimals={false}
              domain={['dataMin', 'dataMax']}
            />
            <YAxis
              {...CHART.axis}
              type="number"
              dataKey="deviationSeconds"
              name={t('cron.chart.deviationShort')}
              tickFormatter={num}
              width={56}
            />
            <ZAxis range={[70, 70]} />
            <Tooltip
              {...CHART.tooltip}
              cursor={{ strokeDasharray: '3 3', stroke: 'var(--border-color)' }}
              content={({ active, payload }) => {
                const point = active && payload?.[0]?.payload
                if (!point) return null

                return (
                  <div style={CHART.tooltip.contentStyle} className="recharts-default-tooltip">
                    <div style={{ ...CHART.tooltip.labelStyle, padding: '8px 10px 0' }}>
                      {point.jobName || t('cron.chart.jobFallback', { index: num(point.index) })}
                    </div>
                    <div style={{ display: 'flex', gap: 12, justifyContent: 'space-between', padding: '0 10px 8px', ...CHART.tooltip.itemStyle }}>
                      <span>{t('cron.columns.deviation')}</span>
                      <strong style={{ color: TONE_COLOR[deviationTone(point.deviationSeconds)] }}>{signedSecs(point.deviationSeconds, 2)}</strong>
                    </div>
                  </div>
                )
              }}
            />
            <ReferenceLine y={0} stroke="var(--text-muted)" strokeDasharray="4 4" />
            <Scatter
              data={chartData}
              shape={({ cx, cy, payload }) => (
                <circle cx={cx} cy={cy} r={5} fill={TONE_COLOR[deviationTone(payload.deviationSeconds)]} fillOpacity={0.85} stroke="var(--surface-1)" strokeWidth={1} />
              )}
            />
          </ScatterChart>
        </ResponsiveContainer>
      </ReportPanel>

      <ReportPanel icon="table_rows" title={t('cron.panels.table')} meta={num(jobs.length)} flush>
        <div className="rp-table-wrap">
          <table className="rp-table">
            <thead>
              <tr>
                <th />
                <th>{t('cron.columns.jobName')}</th>
                <th>{t('cron.columns.scheduledTime')}</th>
                <th>{t('cron.columns.actualTime')}</th>
                <th className="is-num">{t('cron.columns.deviation')}</th>
                <th style={{ width: 140 }} />
              </tr>
            </thead>
            <tbody>
              {pageRows.map((job, i) => {
                const tone = deviationTone(job.DeviationSeconds)
                const rank = (currentPage - 1) * PAGE_SIZE + i + 1

                return (
                  <tr
                    key={job.OccurrenceId || `${job.JobName}-${rank}`}
                    style={job.OccurrenceId ? { cursor: 'pointer' } : undefined}
                    onClick={() => job.OccurrenceId && navigate(`/occurrences/${job.OccurrenceId}`)}
                  >
                    <td><span className="rp-rank">{num(rank)}</span></td>
                    <td className="is-name" title={job.JobName}>
                      {job.JobId ? (
                        <Link to={`/jobs/${job.JobId}`} onClick={(e) => e.stopPropagation()}>{job.JobName}</Link>
                      ) : job.JobName}
                    </td>
                    <td className="is-muted">{formatDateTime(job.ScheduledTime)}</td>
                    <td className="is-muted">{formatDateTime(job.ActualTime)}</td>
                    <td className="is-num"><span className={`rp-pill is-${tone}`}>{signedSecs(job.DeviationSeconds, 1)}</span></td>
                    <td>
                      <Meter
                        value={maxDeviation > 0 ? (Math.abs(job.DeviationSeconds) / maxDeviation) * 100 : 0}
                        tone={tone}
                      />
                    </td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        </div>
        {jobs.length > PAGE_SIZE && (
          <div style={{ padding: '0 16px 12px' }}>
            <Pagination page={currentPage} pageSize={PAGE_SIZE} totalCount={jobs.length} onPageChange={setCurrentPage} />
          </div>
        )}
      </ReportPanel>
    </>
  )
}

function CronScheduleVsActualReport() {
  const { t } = useTranslation('reports')

  return (
    <ReportShell metricType="CronScheduleVsActual" icon="schedule" tone="warn" description={t('cron.description')}>
      {(data, report) => <CronScheduleBody key={report.id} data={data} />}
    </ReportShell>
  )
}

export default CronScheduleVsActualReport
