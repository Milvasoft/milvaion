import { useTranslation } from 'react-i18next'
import { BarChart, Bar, XAxis, YAxis, CartesianGrid, Tooltip, ResponsiveContainer, Cell } from 'recharts'
import ReportShell from './ReportShell'
import { ReportKpis, ReportPanel, Meter } from './ReportKit'
import { CHART, TONE_COLOR } from './reportTheme'
import { num, secs } from './reportFormat'

const shortName = (name) => (name.length > 32 ? name.substring(0, 32) + '…' : name)

/** The tone of a duration relative to the slowest one (higher is worse). */
const relativeTone = (ratio) => (ratio >= 75 ? 'bad' : ratio >= 40 ? 'warn' : 'good')

function TopSlowBody({ data }) {
  const { t } = useTranslation('reports')

  const jobs = data.Jobs
    .map(job => ({
      jobName: shortName(job.JobName),
      fullJobName: job.JobName,
      duration: Number((job.AverageDurationMs / 1000).toFixed(2)),
      occurrences: job.OccurrenceCount,
    }))
    .sort((a, b) => b.duration - a.duration)
    .map((job, _, list) => {
      const ratio = list[0].duration > 0 ? (job.duration / list[0].duration) * 100 : 0
      return { ...job, ratio, tone: relativeTone(ratio) }
    })

  const slowest = jobs[0]
  const totalOccurrences = jobs.reduce((sum, job) => sum + job.occurrences, 0)
  const weightedAvg = totalOccurrences > 0
    ? jobs.reduce((sum, job) => sum + job.duration * job.occurrences, 0) / totalOccurrences
    : 0

  return (
    <>
      <ReportKpis
        items={[
          {
            key: 'slowest',
            icon: 'hourglass_top',
            label: t('topSlow.slowestJob'),
            value: slowest?.fullJobName || t('na'),
            title: slowest?.fullJobName,
            tone: 'bad',
            sub: slowest ? t('stats.average', { value: secs(slowest.duration) }) : undefined,
          },
          { key: 'avg', icon: 'avg_pace', label: t('topSlow.tooltip'), value: secs(weightedAvg, 2), tone: 'warn' },
          { key: 'jobs', icon: 'work', label: t('stats.totalJobsAnalyzed'), value: num(jobs.length), tone: 'accent' },
          { key: 'runs', icon: 'play_circle', label: t('topSlow.totalExecutions'), value: num(totalOccurrences), tone: 'run' },
        ]}
      />

      <ReportPanel icon="bar_chart" title={t('topSlow.chart')} meta={num(jobs.length)}>
        <ResponsiveContainer width="100%" height={Math.max(320, jobs.length * 36 + 40)}>
          <BarChart data={jobs} layout="vertical" margin={CHART.margin}>
            <CartesianGrid {...CHART.grid} vertical horizontal={false} />
            <XAxis type="number" {...CHART.axis} tickFormatter={num} />
            <YAxis type="category" dataKey="jobName" {...CHART.axis} width={190} />
            <Tooltip
              {...CHART.tooltip}
              formatter={(value) => [secs(value), t('topSlow.tooltip')]}
              labelFormatter={(label) => {
                const item = jobs.find(d => d.jobName === label)
                return item ? t('topSlow.tooltipLabel', { name: item.fullJobName, count: item.occurrences }) : label
              }}
            />
            <Bar dataKey="duration" name={t('topSlow.series')} radius={[0, 4, 4, 0]} maxBarSize={18}>
              {jobs.map((entry) => (
                <Cell key={entry.fullJobName} fill={TONE_COLOR[entry.tone]} />
              ))}
            </Bar>
          </BarChart>
        </ResponsiveContainer>
      </ReportPanel>

      <ReportPanel icon="format_list_numbered" title={t('topSlow.table')} meta={num(jobs.length)} flush>
        <div className="rp-table-wrap">
          <table className="rp-table">
            <thead>
              <tr>
                <th>#</th>
                <th>{t('topSlow.job')}</th>
                <th className="is-num">{t('topSlow.tooltip')}</th>
                <th className="is-num">{t('topSlow.totalExecutions')}</th>
                <th>{t('topSlow.relative')}</th>
              </tr>
            </thead>
            <tbody>
              {jobs.map((job, index) => (
                <tr key={job.fullJobName}>
                  <td><span className="rp-rank">{num(index + 1)}</span></td>
                  <td className="is-name" title={job.fullJobName}>{job.fullJobName}</td>
                  <td className="is-num">{secs(job.duration, 2)}</td>
                  <td className="is-num">{num(job.occurrences)}</td>
                  <td style={{ minWidth: 140 }}><Meter value={job.ratio} tone={job.tone} /></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </ReportPanel>
    </>
  )
}

function TopSlowJobsReport() {
  const { t } = useTranslation('reports')

  return (
    <ReportShell metricType="TopSlowJobs" icon="hourglass_empty" tone="warn" description={t('types.TopSlowJobs.summary')}>
      {(data) => <TopSlowBody data={data} />}
    </ReportShell>
  )
}

export default TopSlowJobsReport
