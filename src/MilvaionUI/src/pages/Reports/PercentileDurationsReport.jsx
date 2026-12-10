import { useTranslation } from 'react-i18next'
import { BarChart, Bar, XAxis, YAxis, CartesianGrid, Tooltip, Legend, ResponsiveContainer } from 'recharts'
import ReportShell from './ReportShell'
import { ReportKpis, ReportPanel, Meter } from './ReportKit'
import { CHART, TONE_COLOR } from './reportTheme'
import { num, secs } from './reportFormat'

const shortName = (name) => (name.length > 28 ? name.substring(0, 28) + '…' : name)

/** The tone of a duration relative to the slowest one (higher is worse). */
const relativeTone = (ratio) => (ratio >= 75 ? 'bad' : ratio >= 40 ? 'warn' : 'good')

function PercentileBody({ data }) {
  const { t } = useTranslation('reports')

  const jobs = Object.entries(data.Jobs)
    .map(([jobName, percentiles]) => ({
      jobName: shortName(jobName),
      fullJobName: jobName,
      P50: Number((percentiles.P50 / 1000).toFixed(2)),
      P95: Number((percentiles.P95 / 1000).toFixed(2)),
      P99: Number((percentiles.P99 / 1000).toFixed(2)),
    }))
    .sort((a, b) => b.P99 - a.P99)

  const totalJobs = jobs.length
  const slowest = jobs[0]
  const maxP99 = slowest?.P99 || 0
  const avgP50 = jobs.reduce((sum, j) => sum + j.P50, 0) / totalJobs
  const avgP95 = jobs.reduce((sum, j) => sum + j.P95, 0) / totalJobs

  return (
    <>
      <ReportKpis
        items={[
          { key: 'jobs', icon: 'work', label: t('stats.totalJobsAnalyzed'), value: num(totalJobs), tone: 'accent' },
          { key: 'p50', icon: 'timer', label: t('percentile.avgP50'), value: secs(avgP50, 2), tone: 'good' },
          { key: 'p95', icon: 'avg_pace', label: t('percentile.avgP95'), value: secs(avgP95, 2), tone: 'warn' },
          { key: 'p99', icon: 'hourglass_top', label: t('percentile.highestP99'), value: secs(maxP99, 2), tone: 'bad', sub: slowest?.fullJobName, title: slowest?.fullJobName },
        ]}
      />

      <ReportPanel icon="bar_chart" title={t('percentile.chart')} meta={num(totalJobs)}>
        <ResponsiveContainer width="100%" height={Math.max(320, totalJobs * 44 + 60)}>
          <BarChart data={jobs} layout="vertical" margin={CHART.margin} barGap={2}>
            <CartesianGrid {...CHART.grid} vertical horizontal={false} />
            <XAxis type="number" {...CHART.axis} tickFormatter={num} />
            <YAxis type="category" dataKey="jobName" {...CHART.axis} width={180} />
            <Tooltip
              {...CHART.tooltip}
              formatter={(value, name) => [secs(value), name]}
              labelFormatter={(label) => jobs.find(d => d.jobName === label)?.fullJobName || label}
            />
            <Legend {...CHART.legend} />
            <Bar dataKey="P50" fill={TONE_COLOR.good} name={t('percentile.p50')} radius={[0, 4, 4, 0]} maxBarSize={12} />
            <Bar dataKey="P95" fill={TONE_COLOR.warn} name={t('percentile.p95')} radius={[0, 4, 4, 0]} maxBarSize={12} />
            <Bar dataKey="P99" fill={TONE_COLOR.bad} name={t('percentile.p99')} radius={[0, 4, 4, 0]} maxBarSize={12} />
          </BarChart>
        </ResponsiveContainer>
      </ReportPanel>

      <ReportPanel icon="format_list_numbered" title={t('percentile.table')} meta={num(totalJobs)} flush>
        <div className="rp-table-wrap">
          <table className="rp-table">
            <thead>
              <tr>
                <th>#</th>
                <th>{t('percentile.job')}</th>
                <th className="is-num">{t('percentile.p50')}</th>
                <th className="is-num">{t('percentile.p95')}</th>
                <th className="is-num">{t('percentile.p99')}</th>
                <th>{t('percentile.relative')}</th>
              </tr>
            </thead>
            <tbody>
              {jobs.map((job, index) => {
                const ratio = maxP99 > 0 ? (job.P99 / maxP99) * 100 : 0

                return (
                  <tr key={job.fullJobName}>
                    <td><span className="rp-rank">{num(index + 1)}</span></td>
                    <td className="is-name" title={job.fullJobName}>{job.fullJobName}</td>
                    <td className="is-num">{secs(job.P50, 2)}</td>
                    <td className="is-num">{secs(job.P95, 2)}</td>
                    <td className="is-num">{secs(job.P99, 2)}</td>
                    <td style={{ minWidth: 140 }}><Meter value={ratio} tone={relativeTone(ratio)} /></td>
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

function PercentileDurationsReport() {
  const { t } = useTranslation('reports')

  return (
    <ReportShell metricType="PercentileDurations" icon="show_chart" tone="run" description={t('types.PercentileDurations.summary')}>
      {(data) => <PercentileBody data={data} />}
    </ReportShell>
  )
}

export default PercentileDurationsReport
