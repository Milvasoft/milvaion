import { useState } from 'react'
import { Trans, useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'
import { ListSearch } from '../../components/ListPage'
import ReportShell from './ReportShell'
import { ReportKpis, Meter } from './ReportKit'
import { successTone, TONE_COLOR } from './reportTheme'
import { num, pct } from './reportFormat'

function JobHealthBody({ data }) {
  const { t } = useTranslation('reports')
  const [searchQuery, setSearchQuery] = useState('')
  const [minSuccessRate, setMinSuccessRate] = useState(0)
  const [activeFilter, setActiveFilter] = useState(null) // null | 'healthy' | 'warning' | 'critical'

  const jobs = data.Jobs
  const healthyCount = jobs.filter(j => j.SuccessRate >= 95).length
  const warningCount = jobs.filter(j => j.SuccessRate >= 80 && j.SuccessRate < 95).length
  const criticalCount = jobs.filter(j => j.SuccessRate < 80).length

  const healthLabel = (rate) => {
    if (rate >= 95) return t('jobHealth.labels.excellent')
    if (rate >= 80) return t('jobHealth.labels.good')
    if (rate >= 60) return t('jobHealth.labels.fair')
    return t('jobHealth.labels.poor')
  }

  const filtered = jobs
    .filter(job => {
      if (searchQuery && !job.JobName.toLowerCase().includes(searchQuery.toLowerCase())) return false
      if (job.SuccessRate < minSuccessRate) return false
      if (activeFilter === 'healthy' && job.SuccessRate < 95) return false
      if (activeFilter === 'warning' && (job.SuccessRate < 80 || job.SuccessRate >= 95)) return false
      if (activeFilter === 'critical' && job.SuccessRate >= 80) return false
      return true
    })
    .sort((a, b) => a.SuccessRate - b.SuccessRate)

  const toggle = (key) => setActiveFilter(current => (current === key ? null : key))

  return (
    <>
      <ReportKpis
        items={[
          { key: 'all', icon: 'work', label: t('jobHealth.cards.all'), value: num(jobs.length), tone: 'accent', onClick: () => setActiveFilter(null), active: activeFilter === null },
          { key: 'healthy', icon: 'check_circle', label: t('jobHealth.cards.healthy'), value: num(healthyCount), tone: 'good', onClick: () => toggle('healthy'), active: activeFilter === 'healthy' },
          { key: 'warning', icon: 'warning', label: t('jobHealth.cards.warning'), value: num(warningCount), tone: 'warn', onClick: () => toggle('warning'), active: activeFilter === 'warning' },
          { key: 'critical', icon: 'error', label: t('jobHealth.cards.critical'), value: num(criticalCount), tone: 'bad', onClick: () => toggle('critical'), active: activeFilter === 'critical' },
        ]}
      />

      <div className="rp-toolbar">
        <ListSearch value={searchQuery} onChange={setSearchQuery} placeholder={t('jobHealth.search')} />
        <label className="rp-range">
          <span><Trans t={t} i18nKey="jobHealth.minSuccessRate" values={{ value: pct(minSuccessRate, 0) }} components={{ b: <strong /> }} /></span>
          <input type="range" min="0" max="100" value={minSuccessRate} onChange={(e) => setMinSuccessRate(Number(e.target.value))} />
        </label>
      </div>

      {filtered.length === 0 ? (
        <div className="rp-empty">
          <Icon name="filter_list_off" size={36} />
          <h3>{t('jobHealth.noMatch')}</h3>
          <p>{t('jobHealth.noMatchHint')}</p>
        </div>
      ) : (
        <div className="rp-cards">
          {filtered.map(job => {
            const tone = successTone(job.SuccessRate)

            return (
              <article key={job.JobName} className="rp-card">
                <div className="rp-card-h">
                  <h4 title={job.JobName}>{job.JobName}</h4>
                  <span className={`rp-pill is-${tone}`}>{healthLabel(job.SuccessRate)}</span>
                </div>
                <div className="rp-card-score">
                  <strong style={{ color: TONE_COLOR[tone] }}>{pct(job.SuccessRate, 1)}</strong>
                  <span>{t('jobHealth.stats.success')}</span>
                </div>
                <Meter value={job.SuccessRate} tone={tone} />
                <dl className="rp-card-stats">
                  <div><dt>{t('jobHealth.stats.success')}</dt><dd>{num(job.SuccessCount)}</dd></div>
                  <div><dt>{t('jobHealth.stats.failed')}</dt><dd style={job.FailureCount > 0 ? { color: 'var(--error-color)' } : undefined}>{num(job.FailureCount)}</dd></div>
                  <div><dt>{t('jobHealth.stats.total')}</dt><dd>{num(job.TotalOccurrences)}</dd></div>
                </dl>
              </article>
            )
          })}
        </div>
      )}
    </>
  )
}

function JobHealthScoreReport() {
  const { t } = useTranslation('reports')

  return (
    <ReportShell metricType="JobHealthScore" icon="favorite" tone="good" description={t('jobHealth.description')}>
      {(data) => <JobHealthBody data={data} />}
    </ReportShell>
  )
}

export default JobHealthScoreReport
