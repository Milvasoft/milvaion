import { useEffect, useState } from 'react'
import PropTypes from 'prop-types'
import { Trans, useTranslation } from 'react-i18next'
import { Link } from 'react-router-dom'
import Icon from '../../components/Icon'
import workflowService from '../../services/workflowService'
import { useWorkflow } from './workflowLookup'
import { iterationProgress, runPath } from './subWorkflows'
import { formatDate, formatDurationMs } from '../../utils/dateUtils'

/** Above a run started by a Sub-workflow step: which run and step started it. */
export function ParentRunBanner({ run }) {
  const { t } = useTranslation('workflows')
  const [parent, setParent] = useState(undefined)

  useEffect(() => {
    let active = true

    workflowService.getRunDetail(run.parentRunId)
      .then(r => { if (active) setParent(r?.data ?? null) })
      .catch(() => { if (active) setParent(null) })

    return () => { active = false }
  }, [run.parentRunId])

  const step = parent?.steps?.find(s => s.id === run.parentStepId)

  return (
    <div className="wfr-parent" role="note">
      <Icon name="subdirectory_arrow_right" size={18} />
      <span>
        <Trans
          t={t}
          i18nKey={step ? 'subRun.parent.byStep' : 'subRun.parent.byAStep'}
          values={{
            step: step?.stepName,
            run: parent?.workflowName ? t('subRun.parent.runOf', { workflow: parent.workflowName }) : t('subRun.parent.runId', { id: run.parentRunId.substring(0, 8) }),
          }}
          components={{ b: <strong />, navlink: <Link to={runPath(parent?.workflowId, run.parentRunId)} /> }}
        />
        {run.depth > 1 && <span className="wfr-parent-depth"> · {t('subRun.parent.depth', { depth: run.depth })}</span>}
        {t('subRun.parent.cancelNote')}
      </span>
    </div>
  )
}

ParentRunBanner.propTypes = { run: PropTypes.object.isRequired }

/** A Sub-workflow step in a run: the workflow it runs and the run it started. */
/** Which version a step runs, after the name of the workflow. */
function VersionText({ version }) {
  const { t } = useTranslation('workflows')

  return <>{t('listSeparator')}{version != null ? t('subRun.versionN', { version }) : t('subRun.versionPublished')}</>
}

VersionText.propTypes = { version: PropTypes.number }

export function SubRunPanel({ step, stepRun }) {
  const { t } = useTranslation('workflows')
  const config = step.config ?? {}
  const workflow = useWorkflow(config.workflowId || null)

  return (
    <dl className="wfr-wait">
      <dt>{t('subRun.runs')}</dt>
      <dd>
        {config.workflowId
          ? <Link to={`/workflows/${config.workflowId}`}>{workflow?.name ?? t('subRun.theWorkflow')}</Link>
          : '—'}
        <VersionText version={config.version} />
      </dd>
      <dt>{t('subRun.run')}</dt>
      <dd>
        {stepRun.childRunId
          ? <Link to={runPath(config.workflowId, stepRun.childRunId)}><code>{stepRun.childRunId.substring(0, 8)}…</code> <Icon name="open_in_new" size={12} /></Link>
          : stepRun.status === 0 ? t('subRun.notStarted') : t('subRun.noneStarted')}
      </dd>
      {stepRun.port && (
        <>
          <dt>{t('run.wait.outcome')}</dt>
          <dd>{stepRun.port === 'error' ? t('subRun.outcomeError') : t('subRun.outcomeSuccess')}</dd>
        </>
      )}
    </dl>
  )
}

SubRunPanel.propTypes = { step: PropTypes.object.isRequired, stepRun: PropTypes.object.isRequired }

const iterationColor = { 0: 'pending', 1: 'running', 2: 'completed', 3: 'failed', 4: 'skipped', 5: 'cancelled', 6: 'delayed' }

// The statuses each item filter lists; the same split iterationProgress counts by.
const ITEM_FILTERS = { failed: [3, 5], running: [1] }

/** A ForEach step in a run: how far it got, and every item with its run. */
export function ForEachPanel({ step, stepRun }) {
  const { t } = useTranslation('workflows')
  const { t: tv } = useTranslation('workflowView')
  const config = step.config ?? {}
  const workflow = useWorkflow(config.workflowId || null)
  const iterations = [...(stepRun.iterations ?? [])].sort((a, b) => a.iteration - b.iteration)
  const progress = iterationProgress(iterations)
  const percent = progress.total ? Math.round((progress.done / progress.total) * 100) : 0
  // Which items the table lists: all, those that failed, or those running now.
  const [filter, setFilter] = useState('all')
  const filters = { all: progress.total, failed: progress.failed, running: progress.running }
  const shown = filter === 'all' ? iterations : iterations.filter(item => ITEM_FILTERS[filter].includes(item.status))

  return (
    <div className="wfr-foreach">
      <dl className="wfr-wait">
        <dt>{t('subRun.runs')}</dt>
        <dd>
          {config.workflowId ? <Link to={`/workflows/${config.workflowId}`}>{workflow?.name ?? t('subRun.theWorkflow')}</Link> : '—'}
          <VersionText version={config.version} />
          {t('listSeparator')}{t('subRun.atATime', { concurrency: config.concurrency ?? 5 })}
        </dd>
        <dt>{t('subRun.items')}</dt>
        <dd>
          {progress.total === 0
            ? (stepRun.status === 2 ? t('subRun.listEmpty') : t('subRun.notStarted'))
            : [
              t('subRun.progress', { done: progress.done, total: progress.total, succeeded: progress.succeeded, failed: progress.failed }),
              progress.running ? t('subRun.progressRunning', { running: progress.running }) : null,
              progress.pending ? t('subRun.progressPending', { pending: progress.pending }) : null,
            ].filter(Boolean).join(t('listSeparator'))}
        </dd>
      </dl>

      {progress.total > 0 && (
        <div className="wfr-foreach-bar" role="progressbar" aria-valuemin={0} aria-valuemax={progress.total} aria-valuenow={progress.done} aria-label={t('subRun.itemsEnded')}>
          <span className="wfr-foreach-bar-ok" style={{ width: `${(progress.succeeded / progress.total) * 100}%` }} />
          <span className="wfr-foreach-bar-failed" style={{ width: `${(progress.failed / progress.total) * 100}%` }} />
          <span className="wfr-foreach-bar-label">{percent}%</span>
        </div>
      )}

      {iterations.length > 0 && (
        <div className="wv-seg" role="group" aria-label={tv('items.filterLabel')}>
          {Object.entries(filters).map(([key, count]) => (
            <button key={key} type="button" className={filter === key ? 'on' : ''} aria-pressed={filter === key} onClick={() => setFilter(key)}>
              {tv(`items.filters.${key}`)} <span className="wv-seg-n">{count}</span>
            </button>
          ))}
        </div>
      )}

      {iterations.length > 0 && shown.length === 0 && <div className="wv-empty">{tv('items.noneMatch')}</div>}

      {shown.length > 0 && (
        <div className="wfr-foreach-list mv-table-wrap">
          <table className="mv-table">
            <thead>
              <tr>
                <th className="mv-col-tight">{t('subRun.item')}</th>
                <th className="mv-col-tight">{t('common:fields.status')}</th>
                <th className="mv-col-tight">{t('subRun.run')}</th>
                <th className="mv-col-tight">{t('common:fields.duration')}</th>
                <th>{t('common:fields.error')}</th>
              </tr>
            </thead>
            <tbody>
              {shown.map(item => (
                <tr key={item.iteration}>
                  <td className="mv-col-tight" title={t('subRun.indexTitle', { index: item.iteration - 1 })}>#{item.iteration}</td>
                  <td className="mv-col-tight">
                    <span className={`wfr-status-badge wfr-status-${iterationColor[item.status]}`}>{iterationColor[item.status] ? t(`stepStatus.${iterationColor[item.status]}`) : undefined}</span>
                  </td>
                  <td className="mv-col-tight">
                    {item.childRunId
                      ? <Link to={runPath(config.workflowId, item.childRunId)}><code>{item.childRunId.substring(0, 8)}…</code></Link>
                      : <span className="mv-table-dim">—</span>}
                  </td>
                  <td className="mv-col-tight" title={item.startedAt ? `${formatDate(item.startedAt)}${item.endedAt ? ` – ${formatDate(item.endedAt)}` : ''}` : undefined}>
                    {item.startedAt && item.endedAt
                      ? formatDurationMs(new Date(item.endedAt) - new Date(item.startedAt))
                      : item.startedAt ? t('subRun.running') : <span className="mv-table-dim">—</span>}
                  </td>
                  <td className="wfr-error-cell">{item.error || <span className="mv-table-dim">—</span>}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </div>
  )
}

ForEachPanel.propTypes = { step: PropTypes.object.isRequired, stepRun: PropTypes.object.isRequired }
