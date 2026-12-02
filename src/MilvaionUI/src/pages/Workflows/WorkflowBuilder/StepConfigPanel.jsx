import { useState, useMemo } from 'react'
import { useLocalStorageState } from '../../../hooks/useLocalStorageState'
import Icon from '../../../components/Icon'
import DataMappingEditor from '../DataMappingEditor'
import ConditionBuilder from './ConditionBuilder'
import { nodeCatalog } from './nodeCatalog'
import NodeDataColumn from './NodeDataColumn'
import StepDataView from './StepDataView'
import ExpressionPreview from './ExpressionPreview'
import { parseResult } from './useSampleRun'
import { upstreamTasks } from './workflowDoc'
import { stepKeys, fieldExpression, hasExpression, insertIntoJson, allowFieldDrop, readFieldDrop, dropPosition } from './fieldRefs'
import StepConnections from './StepConnections'
import JobSelect from '../../../components/JobSelect'

 

// The names the engine uses, in the order of WorkflowStepStatus.
const stepStatusNames = ['Pending', 'Running', 'Completed', 'Failed', 'Skipped', 'Cancelled', 'Delayed']

function SchemaSection({ label, icon, fields, color }) {
  const [open, setOpen] = useState(false)
  if (!fields?.length) return null
  return (
    <div className="wfb-schema-section" style={{ '--schema-color': color }}>
      <button type="button" className="wfb-schema-toggle" onClick={() => setOpen(p => !p)}>
        <Icon name={icon} size={13} />
        <span>{label}</span>
        <span className="wfb-schema-count">{fields.length} field{fields.length !== 1 ? 's' : ''}</span>
        <Icon name={open ? 'expand_less' : 'expand_more'} size={14} className="wfb-schema-chevron" />
      </button>
      {open && (
        <div className="wfb-schema-fields">
          {fields.map(f => (
            <div key={f.name} className="wfb-schema-field" style={f.depth > 0 ? { paddingLeft: `${f.depth * 12 + 8}px` } : undefined}>
              <span className="wfb-schema-field-name">$.{f.name}</span>
              <span className={`wfb-schema-field-type wfb-schema-type--${f.type}`}>{f.format || f.type}</span>
              {f.description && <span className="wfb-schema-field-desc" title={f.description}>{f.description}</span>}
            </div>
          ))}
        </div>
      )}
    </div>
  )
}

/**
 * The panel of a selected step: what reaches it, its parameters, and what it returns. Fields
 * are dragged from the input column into the parameters.
 */
function StepConfigPanel({ step, jobs, allSteps, edges = [], schemasMap = {}, onChange, onClose, onJobResolved = null, onConnect, onSelectEdge, onDeleteEdge, workflowId, sample, onNotice }) {
  // Bu adıma bağlanan adımlar. Condition kuralları ve Merge açıklaması ikisi de
  // bunu kullanıyor - "hangi adımı kontrol ediyorum" sorusunun cevabı burası.
  const parentSteps = useMemo(() => {
    if (!step) return []

    const sourceIds = new Set(edges.filter(e => e.target === step.tempId).map(e => e.source))

    return allSteps.filter(s => sourceIds.has(s.tempId))
  }, [edges, allSteps, step])

  const upstream = useMemo(() => step ? upstreamTasks(allSteps, edges, step.tempId) : [], [allSteps, edges, step])
  const keys = useMemo(() => stepKeys(allSteps), [allSteps])

  // What the expressions of this step can read: the results of the steps before it in the last
  // run, and that run. Steps that did not run are left out, so nothing stands in for them.
  const previewContext = useMemo(() => {
    const steps = {}

    for (const other of upstream) {
      const stepRun = sample.results.get(other.tempId)

      if (!stepRun) continue

      steps[keys.get(other.tempId)] = {
        result: parseResult(stepRun.outputData).value,
        status: stepStatusNames[stepRun.status],
        error: stepRun.error ?? null,
      }
    }

    return { ...(sample.run ? { run: { id: sample.run.id, startedAt: sample.run.startTime } } : {}), steps }
  }, [upstream, keys, sample.results, sample.run])

  const [inputOpen, setInputOpen] = useLocalStorageState('milvaion.workflowBuilder.inputOpen', true)
  const [outputOpen, setOutputOpen] = useLocalStorageState('milvaion.workflowBuilder.outputOpen', true)
  const [inputView, setInputView] = useLocalStorageState('milvaion.workflowBuilder.inputView', 'schema')
  const [outputView, setOutputView] = useLocalStorageState('milvaion.workflowBuilder.outputView', 'schema')

  if (!step) return null

  const update = (field, value) => onChange({ ...step, [field]: value })

  const selectedJob = step.jobId ? jobs.find(j => j.id === step.jobId) : null
  const jobSchema = selectedJob ? (schemasMap[selectedJob.jobType] || { dataFields: [], resultFields: [] }) : null

  const isTask = step.nodeType === 0 || step.nodeType === undefined

  const resultFieldsOf = (other) => schemasMap[jobs.find(j => j.id === other.jobId)?.jobType]?.resultFields ?? []

  const dropOnOverride = (event) => {
    const area = event.currentTarget
    const position = dropPosition(event)
    const field = readFieldDrop(event)

    if (!field || !keys.has(field.stepId)) return

    update('jobDataOverride', insertIntoJson(area.value, position, fieldExpression(keys.get(field.stepId), field.path), field.path))
  }

  let conditionExpression = ''

  try {
    conditionExpression = JSON.parse(step.nodeConfigJson || '{}').expression || ''
  } catch {
    // Bozuk config: ifadeyi boş kabul edip editörün yeniden yazmasına izin veriyoruz.
  }

  return (
    <div className={`wfb-config-panel wfb-config-panel--node${inputOpen ? ' has-input' : ''}${outputOpen ? ' has-output' : ''}`}>
      <NodeDataColumn
        title="Input"
        icon="input"
        side="input"
        open={inputOpen}
        onToggle={() => setInputOpen(o => !o)}
        view={inputView}
        onViewChange={setInputView}
        sample={sample}
        workflowId={workflowId}
      >
        {upstream.length === 0 && <span className="wfb-data-note">No task step comes before this one.</span>}

        {upstream.map(other => (
          <section key={other.tempId} className="wfb-data-step">
            <h4>
              <span title={other.stepName}>{other.stepName || 'Unnamed step'}</span>
              <code title="Its name in expressions">{keys.get(other.tempId)}</code>
            </h4>
            <StepDataView
              stepId={other.tempId}
              resultFields={resultFieldsOf(other)}
              stepRun={sample.results.get(other.tempId)}
              sampleState={sample.state}
              view={inputView}
            />
          </section>
        ))}
      </NodeDataColumn>

      <div className="wfb-node-col wfb-node-col--params">
      <div className="wfb-config-header">
        <h3><Icon name="tune" size={18} /> Parameters</h3>
        <button className="wfb-config-close" onClick={onClose} title="Close">
          <Icon name="chevron_right" size={20} />
        </button>
      </div>

      <div className="wfb-config-body">
        {/* Node Type */}
        <div className="wfb-field">
          <label>Node Type</label>
          <div className="wfb-nodetype-options">
            {nodeCatalog.map(option => {
              const active = (step.nodeType ?? 0) === option.value

              return (
                <button
                  key={option.value}
                  type="button"
                  className={`wfb-nodetype-option${active ? ' is-active' : ''}`}
                  onClick={() => update('nodeType', option.value)}
                >
                  <span className="wfb-nodetype-head">
                    <Icon name={option.icon} size={14} />
                    {option.label}
                  </span>
                  <span className="wfb-nodetype-desc">{option.description}</span>
                </button>
              )
            })}
          </div>
        </div>

        {/* Merge nodes have nothing to configure, so the panel would otherwise be empty
            and give no clue about what the node is waiting for. */}
        {step.nodeType === 2 && (
          <div className="wfb-note">
            <Icon name="call_merge" size={15} />
            <div>
              <strong>
                {parentSteps.length === 0
                  ? 'Nothing connects into this merge yet.'
                  : `Waiting on ${parentSteps.length} incoming ${parentSteps.length === 1 ? 'branch' : 'branches'}.`}
              </strong>
              {parentSteps.length > 0 && (
                <span className="wfb-note-list">
                  {parentSteps.map(s => s.stepName || 'Unnamed step').join(', ')}
                </span>
              )}
              <span>
                Whatever follows this node starts once all of them finish. A merge runs no job and
                needs no configuration.
              </span>
            </div>
          </div>
        )}

        {/* Step Name */}
        <div className="wfb-field">
          <label>Step Name</label>
          <input
            className="wfb-input"
            value={step.stepName}
            onChange={e => update('stepName', e.target.value)}
            placeholder="e.g. Extract Data"
          />
        </div>

        <StepConnections
          step={step}
          steps={allSteps}
          edges={edges}
          onConnect={onConnect}
          onSelectEdge={onSelectEdge}
          onDeleteEdge={onDeleteEdge}
        />

        {/* Job (only for Task nodes) */}
        {isTask && (
          <div className="wfb-field">
            <label>Job</label>
            <JobSelect
              value={step.jobId || ''}
              knownJobs={jobs}
              onChange={(jobId, job) => {
                onJobResolved?.(job)
                update('jobId', jobId)
              }}
              placeholder="— Select Job —"
            />
          </div>
        )}

        {/* Job Schema Preview */}
        {jobSchema?.dataFields?.length > 0 && (
          <div className="wfb-schema-preview">
            <SchemaSection
              label="Input Schema"
              icon="input"
              fields={jobSchema.dataFields}
              color="var(--accent-color)"
            />
          </div>
        )}

        {/* Delay (only for Task nodes — virtual nodes don't support delay yet) */}
        {isTask && (
          <div className="wfb-field">
            <label>Delay (seconds)</label>
            <input
              className="wfb-input"
              type="number"
              min={0}
              value={step.delaySeconds}
              onChange={e => update('delaySeconds', Number(e.target.value) || 0)}
            />
          </div>
        )}

        {/* Node Config (for Condition nodes) */}
        {step.nodeType === 1 && (
          <div className="wfb-field">
            <label>Condition</label>

            {parentSteps.length === 0 && (
              <div className="wfb-note wfb-note--warn">
                <Icon name="warning" size={15} />
                <div>
                  <strong>Nothing connects into this condition yet.</strong>
                  <span>
                    A condition checks the steps feeding into it, so connect at least one before
                    writing rules.
                  </span>
                </div>
              </div>
            )}

            <ConditionBuilder
              expression={conditionExpression}
              parentSteps={upstream}
              onNotice={onNotice}
              schemasMap={schemasMap}
              jobs={jobs}
              onChange={value => update('nodeConfigJson', value ? JSON.stringify({ expression: value }) : null)}
            />

            <span className="wfb-hint">
              Matching sends the flow out of the <strong>true</strong> port, otherwise the{' '}
              <strong>false</strong> port. With no rules it always takes true.
            </span>
          </div>
        )}

        {/* Job Data Override (only for Task nodes) */}
        {isTask && (
          <div className="wfb-field">
            <div className="wfb-field-header">
              <label>Job Data Override</label>
              {step.dataMappings?.length > 0 && (
                <span className="wfb-badge wfb-badge--warn">
                  <Icon name="swap_horiz" size={11} /> Overridden by mappings
                </span>
              )}
            </div>
            <textarea
              className="wfb-textarea"
              rows={4}
              value={step.dataMappings?.length > 0 ? '' : (step.jobDataOverride || '')}
              disabled={step.dataMappings?.length > 0}
              onChange={e => update('jobDataOverride', e.target.value)}
              onDragOver={allowFieldDrop}
              onDrop={dropOnOverride}
              placeholder={step.dataMappings?.length > 0 ? 'Disabled — data mappings are active' : '{"key": "value"}'}
            />

            {hasExpression(step.jobDataOverride) && (
              <ExpressionPreview text={step.jobDataOverride} context={previewContext} hasSample={!!sample.run} />
            )}

            {hasExpression(step.jobDataOverride) && (
              <div className="wfb-note wfb-note--warn">
                <Icon name="warning" size={15} />
                <div>
                  <strong>Steps do not evaluate expressions yet.</strong>
                  <span>
                    The text between the braces is sent to the job exactly as it is written here.
                    Use a data mapping to pass data between steps until the engine evaluates them.
                  </span>
                </div>
              </div>
            )}
          </div>
        )}

        {/* Data Mappings (only for Task nodes) */}
        {isTask && (
          <div className="wfb-field">
            <DataMappingEditor
              mappings={step.dataMappings || []}
              onChange={(newMappings) => {
                const firstMapping = !step.dataMappings?.length && newMappings.length > 0

                // Mappings replace the override, so the first one clears it - in one change.
                onChange({
                  ...step,
                  dataMappings: newMappings,
                  ...(firstMapping && step.jobDataOverride ? { jobDataOverride: '' } : {}),
                })
              }}
              steps={allSteps}
              currentStepTempId={step.tempId}
              jobs={jobs}
              currentStepJobId={step.jobId}
              schemasMap={schemasMap}
              onNotice={onNotice}
            />
          </div>
        )}
      </div>
      </div>

      <NodeDataColumn
        title="Output"
        icon="output"
        side="output"
        open={outputOpen}
        onToggle={() => setOutputOpen(o => !o)}
        view={outputView}
        onViewChange={setOutputView}
        sample={sample}
        workflowId={workflowId}
      >
        {isTask
          ? (
            <StepDataView
              stepId={null}
              resultFields={jobSchema?.resultFields}
              stepRun={sample.results.get(step.tempId)}
              sampleState={sample.state}
              view={outputView}
            />
          )
          : <span className="wfb-data-note">This node runs no job and returns nothing.</span>}
      </NodeDataColumn>
    </div>
  )
}

export default StepConfigPanel
