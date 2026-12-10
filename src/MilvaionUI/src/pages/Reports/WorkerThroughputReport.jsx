import { useTranslation } from 'react-i18next'
import { BarChart, Bar, XAxis, YAxis, CartesianGrid, Tooltip, Legend, ResponsiveContainer } from 'recharts'
import ReportShell from './ReportShell'
import { ReportKpis, ReportPanel, Meter } from './ReportKit'
import { CHART, TONE_COLOR, successTone } from './reportTheme'
import { num, pct, secs } from './reportFormat'

function WorkerThroughputBody({ data }) {
  const { t } = useTranslation('reports')

  const workers = data.Workers
    .map(worker => ({
      workerId: worker.WorkerId,
      Success: worker.SuccessCount,
      Failed: worker.FailureCount,
      avgDuration: Number((worker.AverageDurationMs / 1000).toFixed(2)),
      total: worker.JobCount,
      successRate: worker.JobCount > 0 ? (worker.SuccessCount / worker.JobCount) * 100 : 0,
    }))
    .sort((a, b) => b.total - a.total)

  const totalJobs = workers.reduce((sum, w) => sum + w.total, 0)
  const totalSuccess = workers.reduce((sum, w) => sum + w.Success, 0)
  const totalFailed = workers.reduce((sum, w) => sum + w.Failed, 0)
  const overallRate = totalJobs > 0 ? (totalSuccess / totalJobs) * 100 : 0

  return (
    <>
      <ReportKpis
        items={[
          { key: 'workers', icon: 'dns', label: t('throughput.totalWorkers'), value: num(workers.length), tone: 'accent' },
          { key: 'jobs', icon: 'play_circle', label: t('throughput.totalJobsProcessed'), value: num(totalJobs), tone: 'run' },
          { key: 'rate', icon: 'check_circle', label: t('throughput.successRate'), value: pct(overallRate, 1), tone: successTone(overallRate) },
          { key: 'success', icon: 'task_alt', label: t('throughput.success'), value: num(totalSuccess), tone: 'good' },
          { key: 'failed', icon: 'error', label: t('throughput.failed'), value: num(totalFailed), tone: totalFailed > 0 ? 'bad' : 'idle' },
        ]}
      />

      <ReportPanel icon="stacked_bar_chart" title={t('throughput.chart')} meta={num(workers.length)}>
        <ResponsiveContainer width="100%" height={320}>
          <BarChart data={workers} margin={CHART.margin}>
            <CartesianGrid {...CHART.grid} />
            <XAxis dataKey="workerId" {...CHART.axis} minTickGap={16} interval="preserveStartEnd" />
            <YAxis {...CHART.axis} width={48} tickFormatter={num} />
            <Tooltip
              {...CHART.tooltip}
              formatter={(value, name) => [num(value), name]}
              labelFormatter={(label) => {
                const worker = workers.find(w => w.workerId === label)
                return t('throughput.tooltipLabel', { worker: label, duration: worker ? secs(worker.avgDuration) : '' })
              }}
            />
            <Legend {...CHART.legend} />
            <Bar dataKey="Success" stackId="a" fill={TONE_COLOR.good} name={t('throughput.success')} maxBarSize={48} />
            <Bar dataKey="Failed" stackId="a" fill={TONE_COLOR.bad} name={t('throughput.failed')} radius={[4, 4, 0, 0]} maxBarSize={48} />
          </BarChart>
        </ResponsiveContainer>
      </ReportPanel>

      <ReportPanel icon="format_list_numbered" title={t('throughput.table')} meta={num(workers.length)} flush>
        <div className="rp-table-wrap">
          <table className="rp-table">
            <thead>
              <tr>
                <th>#</th>
                <th>{t('throughput.worker')}</th>
                <th className="is-num">{t('throughput.axis')}</th>
                <th className="is-num">{t('throughput.success')}</th>
                <th className="is-num">{t('throughput.failed')}</th>
                <th>{t('throughput.successRate')}</th>
                <th className="is-num">{t('throughput.avgDuration')}</th>
              </tr>
            </thead>
            <tbody>
              {workers.map((worker, index) => {
                const tone = successTone(worker.successRate)

                return (
                  <tr key={worker.workerId}>
                    <td><span className="rp-rank">{num(index + 1)}</span></td>
                    <td className="is-name" title={worker.workerId}>{worker.workerId}</td>
                    <td className="is-num">{num(worker.total)}</td>
                    <td className="is-num">{num(worker.Success)}</td>
                    <td className="is-num" style={worker.Failed > 0 ? { color: 'var(--error-color)' } : undefined}>{num(worker.Failed)}</td>
                    <td style={{ minWidth: 170 }}>
                      <div style={{ display: 'flex', alignItems: 'center', gap: 10 }}>
                        <Meter value={worker.successRate} tone={tone} />
                        <span className={`rp-pill is-${tone}`}>{pct(worker.successRate, 1)}</span>
                      </div>
                    </td>
                    <td className="is-num">{secs(worker.avgDuration, 2)}</td>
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

function WorkerThroughputReport() {
  const { t } = useTranslation('reports')

  return (
    <ReportShell metricType="WorkerThroughput" icon="speed" tone="run" description={t('types.WorkerThroughput.summary')}>
      {(data) => <WorkerThroughputBody data={data} />}
    </ReportShell>
  )
}

export default WorkerThroughputReport
