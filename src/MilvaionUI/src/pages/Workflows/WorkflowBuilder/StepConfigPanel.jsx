import { useCallback, useState, useMemo } from 'react'
import { useLocalStorageState } from '../../../hooks/useLocalStorageState'
import Icon from '../../../components/Icon'
import { nodeCatalog } from './nodeCatalog'
import NodeDataColumn from './NodeDataColumn'
import StepDataView from './StepDataView'
import { FieldsContext, stepFields } from './stepFields'
import InputEditor from './InputEditor'
import ExpressionField from './ExpressionField'
import DraftInput from './DraftInput'
import { SwitchEditor, MergeEditor, DelayEditor, WaitForEventEditor, PolicyEditor } from './nodeEditors'
import ApprovalEditor from './ApprovalEditor'
import SubWorkflowEditor from './SubWorkflowEditor'
import AgentEditor from './AgentEditor'
import { parseResult } from './useSampleRun'
import { NODE_TYPE, isValidKey, runsWorkflow, upstreamTasks } from './workflowDoc'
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
function StepConfigPanel({ step, jobs, allSteps, edges = [], schemasMap = {}, onChange, onClose, onJobResolved = null, onConnect, onSelectEdge, onDeleteEdge, workflowId, sample, onRenameKey, inputSchemaFields = [] }) {
  const upstream = useMemo(() => step ? upstreamTasks(allSteps, edges, step.tempId) : [], [allSteps, edges, step])

  const resultFieldsOf = useCallback(
    (other) => schemasMap[jobs.find(j => j.id === other.jobId)?.jobType]?.resultFields ?? [],
    [schemasMap, jobs])

  // For picking a field by keyboard; the input column offers the same ones for dragging.
  // The run input first: every step can read it. Its fields come from the input schema, else from the last run's input.
  // Inside a ForEach the input reads the item and its index; the first item of the list in the
  // last run stands in for them in the field picker and the previews.
  const [itemSample, setItemSample] = useState(undefined)
  const isForEach = step?.nodeType === NODE_TYPE.forEach

  const pickable = useMemo(() => [
    ...(isForEach ? [{
      isItem: true,
      key: '',
      stepName: 'Each item',
      fields: stepFields(null, itemSample ?? null).fields,
    }] : []),
    {
      isInput: true,
      key: '',
      stepName: 'Run input',
      fields: stepFields(inputSchemaFields, sample.run?.input ?? null).fields,
    },
    ...upstream.map(other => ({
      key: other.key,
      stepName: other.stepName || 'Unnamed step',
      fields: stepFields(resultFieldsOf(other), parseResult(sample.results.get(other.tempId)?.outputData).value).fields,
    })),
  ], [upstream, resultFieldsOf, sample.results, sample.run, inputSchemaFields, isForEach, itemSample])

  // What the expressions of this step can read: the results of the steps before it in the last
  // run, and that run. Steps that did not run are left out, so nothing stands in for them.
  const previewContext = useMemo(() => {
    if (workflowId && !sample.run && (sample.state === 'idle' || sample.state === 'loading')) return null

    const steps = {}
    const missing = []

    for (const other of upstream) {
      const stepRun = sample.results.get(other.tempId)

      if (!stepRun) {
        missing.push(other.key)
        continue
      }

      steps[other.key] = {
        result: parseResult(stepRun.outputData).value,
        status: stepStatusNames[stepRun.status],
        error: stepRun.error ?? null,
      }
    }

    return {
      ...(sample.run ? { run: { id: sample.run.id, startedAt: sample.run.startTime } } : {}),
      // A run without input reads it as an empty object, as the engine does.
      input: sample.run?.input ?? {},
      steps,
      missing,
    }
  }, [upstream, workflowId, sample.results, sample.run, sample.state])

  const itemContext = useMemo(() => previewContext && isForEach ? { ...previewContext, item: itemSample ?? null, index: 0 } : previewContext, [previewContext, isForEach, itemSample])

  const [inputOpen, setInputOpen] = useLocalStorageState('milvaion.workflowBuilder.inputOpen', true)
  const [outputOpen, setOutputOpen] = useLocalStorageState('milvaion.workflowBuilder.outputOpen', true)
  const [inputView, setInputView] = useLocalStorageState('milvaion.workflowBuilder.inputView', 'schema')
  const [outputView, setOutputView] = useLocalStorageState('milvaion.workflowBuilder.outputView', 'schema')

  if (!step) return null

  const update = (field, value) => onChange({ ...step, [field]: value })

  const selectedJob = step.jobId ? jobs.find(j => j.id === step.jobId) : null
  const jobSchema = selectedJob ? (schemasMap[selectedJob.jobType] || { dataFields: [], resultFields: [] }) : null

  const isTask = step.nodeType === NODE_TYPE.task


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
              <code title="Its name in expressions">{other.key}</code>
            </h4>
            <StepDataView
              stepKey={other.key}
              resultFields={resultFieldsOf(other)}
              stepRun={sample.results.get(other.tempId)}
              sampleState={sample.state}
              view={inputView}
            />
          </section>
        ))}
      </NodeDataColumn>

      <FieldsContext.Provider value={pickable}>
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

        <div className="wfb-field">
          <label>Key</label>
          <DraftInput
            value={step.key}
            aria-label="Key"
            check={key => !isValidKey(key)
              ? 'Use 1 to 50 lowercase letters, digits and underscores, starting with a letter.'
              : allSteps.some(s => s.tempId !== step.tempId && s.key === key) ? 'Another step has this key.' : null}
            onCommit={key => onRenameKey(step.tempId, key)}
          />
          <span className="wfb-hint">Expressions read this step as steps.{step.key}. Renaming it renames it there too.</span>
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

        {isTask && (
          <InputEditor
            text={step.inputText}
            onChange={text => update('inputText', text)}
            context={previewContext}
            schemaFields={jobSchema?.dataFields}
          />
        )}

        {step.nodeType === NODE_TYPE.condition && (
          <div className="wfb-field">
            <label>Expression</label>
            <ExpressionField
              value={step.config?.expression}
              onChange={expression => update('config', { ...step.config, expression })}
              context={previewContext}
              steps={upstream}
              fieldsOf={resultFieldsOf}
              ariaLabel="Condition expression"
            />
            <span className="wfb-hint">
              True sends the flow out of the <strong>true</strong> port, false or null out of the{' '}
              <strong>false</strong> port. Anything else fails the step.
            </span>
          </div>
        )}

        {step.nodeType === NODE_TYPE.switch && (
          <SwitchEditor
            step={step}
            onChange={config => update('config', config)}
            context={previewContext}
            steps={upstream}
            fieldsOf={resultFieldsOf}
          />
        )}

        {step.nodeType === NODE_TYPE.merge && (
          <MergeEditor
            step={step}
            onChange={config => update('config', config)}
            incoming={edges.filter(e => e.target === step.tempId).length}
          />
        )}

        {step.nodeType === NODE_TYPE.delay && (
          <DelayEditor step={step} onChange={config => update('config', config)} context={previewContext} />
        )}

        {step.nodeType === NODE_TYPE.waitForEvent && (
          <WaitForEventEditor step={step} onChange={config => update('config', config)} context={previewContext} />
        )}

        {runsWorkflow(step) && (
          <SubWorkflowEditor
            step={step}
            workflowId={workflowId}
            onChange={changes => onChange({ ...step, ...changes })}
            context={previewContext}
            itemContext={itemContext}
            onItemSample={setItemSample}
          />
        )}

        {step.nodeType === NODE_TYPE.agent && (
          <AgentEditor step={step} jobs={jobs} workflowId={workflowId} onChange={changes => onChange({ ...step, ...changes })} context={previewContext} />
        )}

        {step.nodeType === NODE_TYPE.approval && (
          <ApprovalEditor step={step} onChange={config => update('config', config)} context={previewContext} />
        )}

        {isTask && (
          <>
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

            <PolicyEditor policy={step.policy} onChange={policy => update('policy', policy)} />
          </>
        )}
      </div>
      </div>
      </FieldsContext.Provider>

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
              stepKey={null}
              resultFields={jobSchema?.resultFields}
              stepRun={sample.results.get(step.tempId)}
              sampleState={sample.state}
              view={outputView}
            />
          )
          : step.nodeType === NODE_TYPE.waitForEvent
            ? <span className="wfb-data-note">The payload of the event it receives; nothing when it times out.</span>
            : step.nodeType === NODE_TYPE.subWorkflow
            ? <span className="wfb-data-note">The results of the last steps of the run it starts, by their keys. On error, the error of that run.</span>
            : step.nodeType === NODE_TYPE.agent
            ? <span className="wfb-data-note">The model&apos;s answer: text, and json when the answer is JSON. On error, why it stopped.</span>
            : step.nodeType === NODE_TYPE.forEach
            ? <span className="wfb-data-note">A list with the result of every item&apos;s run, in the order of the items: the results of its last steps by key, or null for an item that failed.</span>
            : step.nodeType === NODE_TYPE.approval
            ? <span className="wfb-data-note">The answer: approved, comment, form, respondedBy, userName, channel, address and respondedAt. Nothing when it times out.</span>
            : <span className="wfb-data-note">This node runs no job and returns nothing.</span>}
      </NodeDataColumn>
    </div>
  )
}

export default StepConfigPanel
