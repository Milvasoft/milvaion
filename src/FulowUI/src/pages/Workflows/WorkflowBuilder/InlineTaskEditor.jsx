import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import Icon from '../../../components/Icon'
import InfoTip from '../../../components/InfoTip'
import Select from '../../../components/Select'
import JobSelect from '../../../components/JobSelect'
import JobDataPanel from '../../../components/JobDataForm'
import jobService from '../../../services/jobService'
import InputEditor from './InputEditor'
import { asExistingJob, inlineConfig, inlineFromJob, inlineTaskOf, isInlineTask, withInlineTask } from './inlineTasks'
import AppStepEditor from './AppStepEditor'
import { connectorCallOf } from './connectorSteps'

/**
 * What a Task step runs: a job made beforehand, or an inline task that picks its worker and job
 * type here and keeps all its job data in the step. The server makes the job of an inline task
 * when the workflow is saved; the workflow owns it.
 */
function InlineTaskEditor({ step, jobs, workers = [], onChange, onJobResolved, context, jobSchema }) {
  const { t } = useTranslation('inlineTasks')
  const inline = isInlineTask(step)
  const task = inlineTaskOf(step)
  const [converting, setConverting] = useState(false)
  const [problem, setProblem] = useState(null)

  // Workers that can run jobs: external ones (Quartz, Hangfire) report their own jobs.
  const usable = workers.filter(w => !w.metadata?.isExternal)
  const worker = task ? usable.find(w => w.workerId === task.workerId) : null
  const unknownWorker = task?.workerId && !worker

  // An existing job's worker, job type and data become the step's own; the job stays.
  const makeInline = async () => {
    setProblem(null)

    if (!step.jobId) {
      onChange({ ...step, config: { ...(step.config ?? {}), ...inlineConfig() } })
      return
    }

    setConverting(true)

    try {
      const response = await jobService.getById(step.jobId)
      const job = response?.data?.data ?? response?.data

      onChange(inlineFromJob(step, { workerId: job?.workerId, jobType: job?.jobType ?? job?.jobNameInWorker, jobData: job?.jobData }))
    } catch {
      setProblem(t('editor.convertFailed'))
    } finally {
      setConverting(false)
    }
  }

  // An app step shows only what its user picks: the connection, the action and its inputs.
  if (inline && connectorCallOf(step))
    return <AppStepEditor step={step} onChange={onChange} workers={workers} context={context} />

  return (
    <>
      <div className="wfb-field">
        <label><InfoTip text={inline ? t('editor.inlineHint') : t('editor.existingHint')} />{t('editor.runs')}</label>
        <div className="jdf-view" role="tablist" aria-label={t('editor.runs')}>
          <button data-tour="task.existing-job" type="button" role="tab" aria-selected={!inline} className={!inline ? 'is-on' : ''} onClick={() => inline && onChange(asExistingJob(step))}>
            <Icon name="work" size={16} />{t('editor.existingJob')}
          </button>
          <button data-tour="task.inline" type="button" role="tab" aria-selected={inline} className={inline ? 'is-on' : ''} disabled={converting} onClick={() => !inline && makeInline()}>
            <Icon name="bolt" size={16} />{t('editor.inlineTask')}
          </button>
        </div>
        {problem && <span className="wfb-data-note wfb-data-note--problem">{problem}</span>}
      </div>

      {!inline && (
        <div className="wfb-field">
          <label>{t('builder:panel.job')}</label>
          <JobSelect
            data-tour="task.job"
            value={step.jobId || ''}
            knownJobs={jobs}
            onChange={(jobId, job) => {
              onJobResolved?.(job)
              onChange({ ...step, jobId })
            }}
            placeholder={t('builder:panel.selectJob')}
          />
        </div>
      )}

      {inline && (
        <>
          <div className="wfb-field">
            <label>{t('editor.worker')}</label>
            <Select data-tour="task.worker" className="wfb-select" value={task.workerId} onChange={e => onChange(withInlineTask(step, { workerId: e.target.value }))} aria-label={t('editor.worker')}>
              <option value="">{t('editor.pickWorker')}</option>
              {unknownWorker && <option value={task.workerId}>{t('editor.offlineWorker', { id: task.workerId })}</option>}
              {usable.map(w => <option key={w.workerId} value={w.workerId}>{w.displayName || w.workerId}</option>)}
            </Select>
          </div>

          <div className="wfb-field">
            <label>{t('editor.jobType')}</label>
            <Select
              data-tour="task.job-type"
              className="wfb-select"
              value={task.jobType}
              disabled={!task.workerId}
              onChange={e => onChange(withInlineTask(step, { jobType: e.target.value }))}
              aria-label={t('editor.jobType')}
            >
              <option value="">{task.workerId ? t('editor.pickJobType') : t('editor.workerFirst')}</option>
              {task.jobType && !worker?.jobNames?.includes(task.jobType) && <option value={task.jobType}>{task.jobType}</option>}
              {(worker?.jobNames ?? []).map(name => <option key={name} value={name}>{name}</option>)}
            </Select>
            {unknownWorker && <span className="wfb-hint">{t('editor.offlineHint')}</span>}
          </div>

          <div className="wfb-field">
            <label><InfoTip text={t('editor.jobDataHint')} />{t('editor.jobData')}</label>
            <JobDataPanel
              schema={worker?.jobDataDefinitions?.[task.jobType]}
              value={step.inputText || '{}'}
              onChange={text => onChange({ ...step, inputText: text })}
              jobName={task.jobType}
              jsonView={(
                <InputEditor
                  text={step.inputText}
                  onChange={text => onChange({ ...step, inputText: text })}
                  context={context}
                  schemaFields={jobSchema?.dataFields}
                />
              )}
            />
          </div>
        </>
      )}

      {!inline && (
        <InputEditor
          text={step.inputText}
          onChange={text => onChange({ ...step, inputText: text })}
          context={context}
          schemaFields={jobSchema?.dataFields}
        />
      )}
    </>
  )
}

export default InlineTaskEditor
