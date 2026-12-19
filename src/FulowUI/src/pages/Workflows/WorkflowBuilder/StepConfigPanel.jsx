import { useCallback, useState, useMemo } from 'react'
import { useTranslation } from 'react-i18next'
import { useLocalStorageState } from '../../../hooks/useLocalStorageState'
import Icon from '../../../components/Icon'
import InfoTip from '../../../components/InfoTip'
import RateLimitUses from '../../../components/RateLimitUses'
import Select from '../../../components/Select'
import { switchableTypes } from './nodeCatalog'
import InlineTaskEditor from './InlineTaskEditor'
import TransformEditor from './TransformEditor'
import KvNodeEditor from './KvNodeEditor'
import FileDataEditor from './FileDataEditor'
import KnowledgeNodeEditor from './KnowledgeNodeEditor'
import { jobTypeOfStep } from './inlineTasks'
import NodeDataColumn from './NodeDataColumn'
import ColumnResizer from './ColumnResizer'
import StepDataView from './StepDataView'
import CodeRunPanel from './CodeRunPanel'
import { CodeRunContext } from '../../../components/CodeEditor/CodeRunContext'
import { FieldsContext, stepFields } from './stepFields'
import ConditionBuilder from './ConditionBuilder'
import { FILE_DATA_NODE_TYPE } from './fileDataNode'
import { KV_NODE_TYPE } from './kvNode'
import { KNOWLEDGE_NODE_TYPE, knowledgeOperationOf } from './knowledgeNode'
import DraftInput from './DraftInput'
import FieldDropZone from './FieldDropZone'
import { SwitchEditor, MergeEditor, DelayEditor, WaitForEventEditor, PolicyEditor } from './nodeEditors'
import ApprovalEditor from './ApprovalEditor'
import SubWorkflowEditor from './SubWorkflowEditor'
import AgentEditor from './AgentEditor'
import InputEditor from './InputEditor'
import PinnedOutput from './PinnedOutput'
import { parseResult } from './useSampleRun'
import { NODE_TYPE, isValidKey, runsWorkflow, upstreamSteps } from './workflowDoc'
import StepConnections from './StepConnections'

 

// The names the engine uses, in the order of WorkflowStepStatus.
const stepStatusNames = ['Pending', 'Running', 'Completed', 'Failed', 'Skipped', 'Cancelled', 'Delayed']

function SchemaSection({ label, icon, fields, color }) {
  const { t } = useTranslation('builder')
  const [open, setOpen] = useState(false)
  if (!fields?.length) return null
  return (
    <div className="wfb-schema-section" style={{ '--schema-color': color }}>
      <button type="button" className="wfb-schema-toggle" onClick={() => setOpen(p => !p)}>
        <Icon name={icon} size={13} />
        <span>{label}</span>
        <span className="wfb-schema-count">{t('panel.fieldCount', { count: fields.length })}</span>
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
function StepConfigPanel({ step, jobs, allSteps, edges = [], schemasMap = {}, onChange, onClose, onJobResolved = null, onSelectEdge, onDeleteEdge, workflowId, sample, onRenameKey, inputSchemaFields = [], workers = [], onTest = null, testing = false, pinned = undefined, onPin = null }) {
  const { t } = useTranslation('builder')
  const upstream = useMemo(() => step ? upstreamSteps(allSteps, edges, step.tempId) : [], [allSteps, edges, step])

  const resultFieldsOf = useCallback(
    (other) => schemasMap[jobTypeOfStep(other, jobs)]?.resultFields ?? [],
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
      stepName: t('panel.eachItem'),
      fields: stepFields(null, itemSample ?? null).fields,
    }] : []),
    {
      isInput: true,
      key: '',
      stepName: t('panel.runInput'),
      fields: stepFields(inputSchemaFields, sample.run?.input ?? null).fields,
    },
    ...upstream.map(other => ({
      key: other.key,
      stepName: other.stepName || t('step.unnamed'),
      fields: stepFields(resultFieldsOf(other), parseResult(sample.results.get(other.tempId)?.outputData).value).fields,
    })),
  ], [upstream, resultFieldsOf, sample.results, sample.run, inputSchemaFields, isForEach, itemSample, t])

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

  const [inputOpen, setInputOpen] = useLocalStorageState('fulow.workflowBuilder.inputOpen', true)
  const [outputOpen, setOutputOpen] = useLocalStorageState('fulow.workflowBuilder.outputOpen', true)
  const [inputView, setInputView] = useLocalStorageState('fulow.workflowBuilder.inputView', 'schema')
  const [outputView, setOutputView] = useLocalStorageState('fulow.workflowBuilder.outputView', 'schema')
  // Widths the user dragged the side columns to; null is the default.
  const [inputWidth, setInputWidth] = useLocalStorageState('fulow.workflowBuilder.inputWidth', null)
  const [outputWidth, setOutputWidth] = useLocalStorageState('fulow.workflowBuilder.outputWidth', null)

  if (!step) return null

  const update = (field, value) => onChange({ ...step, [field]: value })

  const selectedJob = step.jobId ? jobs.find(j => j.id === step.jobId) : null
  const stepJobType = jobTypeOfStep(step, jobs)
  const jobSchema = selectedJob || stepJobType ? (schemasMap[stepJobType] || { dataFields: [], resultFields: [] }) : null

  const isTask = step.nodeType === NODE_TYPE.task
  // The box a step is in, if any: its steps read the box's input as `input`, and each other.
  const box = step.parentId ? allSteps.find(s => s.tempId === step.parentId) ?? null : null
  const lastOutput = sample.results.get(step.tempId)?.outputData
  const lastValue = lastOutput == null ? undefined : parseResult(lastOutput).value

  return (
    <div
      className={`wfb-config-panel wfb-config-panel--node${inputOpen ? ' has-input' : ''}${outputOpen ? ' has-output' : ''}`}
      style={{
        ...(inputWidth ? { '--wfb-input-w': `${inputWidth}px` } : {}),
        ...(outputWidth ? { '--wfb-output-w': `${outputWidth}px` } : {}),
      }}
    >
      <NodeDataColumn
        title={t('panel.input')}
        icon="input"
        side="input"
        open={inputOpen}
        onToggle={() => setInputOpen(o => !o)}
        view={inputView}
        onViewChange={setInputView}
        sample={sample}
        workflowId={workflowId}
      >
        {upstream.length === 0 && <span className="wfb-data-note">{t('data.noUpstream')}</span>}

        {upstream.map(other => (
          <section key={other.tempId} className="wfb-data-step">
            <h4>
              <span title={other.stepName}>{other.stepName || t('step.unnamed')}</span>
              <code title={t('panel.keyTitle')}>{other.key}</code>
            </h4>
            <StepDataView
              stepKey={other.key}
              resultFields={resultFieldsOf(other)}
              stepRun={sample.results.get(other.tempId)}
              sampleState={sample.state}
              view={inputView}
              engine={other.nodeType !== NODE_TYPE.task}
            />
          </section>
        ))}
      </NodeDataColumn>

      <CodeRunContext.Provider value={<CodeRunPanel onTest={onTest} testing={testing} stepRun={sample.results.get(step.tempId)} sampleState={sample.state} resultFields={jobSchema?.resultFields} />}>
      <FieldsContext.Provider value={pickable}>
      {/* The guided tour also lists the fields without a tag of their own, such as those a job or an app brings. */}
      <div className="wfb-node-col wfb-node-col--params" data-tour-scope="step.params">
      {inputOpen && <ColumnResizer side="input" columnSelector=".wfb-node-col--input" width={inputWidth} onWidth={setInputWidth} label={t('panel.resizeInput')} />}
      {outputOpen && <ColumnResizer side="output" columnSelector=".wfb-node-col--output" width={outputWidth} onWidth={setOutputWidth} label={t('panel.resizeOutput')} />}
      <div className="wfb-config-header">
        <h3><Icon name="tune" size={18} /> {t('panel.parameters')}</h3>
        {onTest && (
          <button type="button" className="wfb-config-test" data-tour="step.test" onClick={onTest} disabled={testing} title={t('test.stepTitleHint')}>
            <Icon name={testing ? 'hourglass_empty' : 'play_arrow'} size={16} /> {testing ? t('test.testing') : t('test.step')}
          </button>
        )}
        <button className="wfb-config-close" onClick={onClose} title={t('common:actions.close')}>
          <Icon name="chevron_right" size={20} />
        </button>
      </div>

      {/* Fields of the Input column can be dropped on any text box of the settings. */}
      <FieldDropZone className="wfb-config-body">
        {/* Node Type */}
        <div className="wfb-field">
          <label>{t('panel.nodeType')}</label>
          {/* A dropdown, so the panel starts with the step's own settings; each type shows its icon and what it does. */}
          <Select
            className="wfb-select"
            value={step.nodeType ?? 0}
            onChange={e => update('nodeType', Number(e.target.value))}
            aria-label={t('panel.nodeType')}
          >
            {switchableTypes().map(option => (
              <option key={option.value} value={option.value} data-icon={option.icon} data-description={option.description}>{option.label}</option>
            ))}
          </Select>
        </div>

        {/* Step Name */}
        <div className="wfb-field">
          <label>{t('panel.stepName')}</label>
          <input
            data-field-drop="off"
            className="wfb-input"
            value={step.stepName}
            onChange={e => update('stepName', e.target.value)}
            placeholder={t('panel.stepNamePlaceholder')}
          />
        </div>

        <div className="wfb-field">
          <label><InfoTip text={t('panel.keyHint', { reference: `steps.${step.key}` })} />{t('panel.key')}</label>
          <DraftInput
            data-field-drop="off"
            value={step.key}
            aria-label={t('panel.key')}
            check={key => !isValidKey(key)
              ? t('panel.keyInvalid')
              : allSteps.some(s => s.tempId !== step.tempId && s.key === key) ? t('panel.keyTaken') : null}
            onCommit={key => onRenameKey(step.tempId, key)}
          />
        </div>

        {box && (
          <div className="wfb-box-note" role="note">
            <Icon name={box.nodeType === NODE_TYPE.tryCatch ? 'shield' : 'repeat'} size={15} />
            <span>{t(box.nodeType === NODE_TYPE.tryCatch ? 'box.insideTry' : 'box.insideEach', { name: box.stepName || box.key, input: '{{ input }}' })}</span>
          </div>
        )}

        <StepConnections
          step={step}
          steps={allSteps}
          edges={edges}
          onSelectEdge={onSelectEdge}
          onDeleteEdge={onDeleteEdge}
        />

        {/* Job (only for Task nodes) */}
        {isTask && (
          <InlineTaskEditor
            step={step}
            jobs={jobs}
            workers={workers}
            onChange={onChange}
            onJobResolved={onJobResolved}
            context={previewContext}
            jobSchema={jobSchema}
          />
        )}

        {/* Job Schema Preview */}
        {jobSchema?.dataFields?.length > 0 && (
          <div className="wfb-schema-preview">
            <SchemaSection
              label={t('schema.title')}
              icon="input"
              fields={jobSchema.dataFields}
              color="var(--accent-color)"
            />
          </div>
        )}

        {step.nodeType === NODE_TYPE.transform && (
          <TransformEditor step={step} onChange={config => update('config', config)} context={previewContext} />
        )}

        {step.nodeType === NODE_TYPE.kvStore && (
          <KvNodeEditor step={step} onChange={config => update('config', config)} context={previewContext} />
        )}

        {step.nodeType === NODE_TYPE.fileData && (
          <FileDataEditor step={step} onChange={config => update('config', config)} context={previewContext} />
        )}

        {step.nodeType === NODE_TYPE.knowledge && (
          <KnowledgeNodeEditor key={step.tempId} step={step} onChange={config => update('config', config)} context={previewContext} />
        )}

        {step.nodeType === NODE_TYPE.condition && (
          <div className="wfb-field">
            <label>{t('cond.label')}</label>
            <ConditionBuilder
              config={step.config ?? {}}
              onChange={config => update('config', config)}
              context={previewContext}
              steps={upstream}
              fieldsOf={resultFieldsOf}
            />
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

        {step.nodeType === NODE_TYPE.tryCatch && (
          <>
            <span className="wfb-hint">{t('box.tryHelp')}</span>
            <InputEditor
              text={step.inputText}
              onChange={text => update('inputText', text)}
              context={previewContext}
              emptyNote={t('box.tryInputEmpty')}
              title={t('box.tryInput')}
              hint={t('box.tryInputHint', { input: '{{ input }}' })}
            />
          </>
        )}

        {(runsWorkflow(step) || step.nodeType === NODE_TYPE.forEach) && (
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
              <label>{t('panel.delaySeconds')}</label>
              <input
                className="wfb-input"
                type="number"
                min={0}
                value={step.delaySeconds}
                onChange={e => update('delaySeconds', Number(e.target.value) || 0)}
              />
            </div>

            <PolicyEditor policy={step.policy} onChange={policy => update('policy', policy)} />

            <div className="wfb-field">
              <label><InfoTip text={t('panel.rateLimitsHint')} />{t('panel.rateLimits')}</label>
              <RateLimitUses value={step.rateLimits ?? []} onChange={uses => update('rateLimits', uses.length > 0 ? uses : null)} />
            </div>
          </>
        )}
      </FieldDropZone>
      </div>
      </FieldsContext.Provider>
      </CodeRunContext.Provider>

      <NodeDataColumn
        title={t('panel.output')}
        icon="output"
        side="output"
        open={outputOpen}
        onToggle={() => setOutputOpen(o => !o)}
        view={outputView}
        onViewChange={setOutputView}
        sample={sample}
        workflowId={workflowId}
      >
        {onPin && workflowId && <PinnedOutput step={step} pinned={pinned} lastOutput={lastValue} onPin={onPin} />}

        {/* Steps that run in the engine (a file read, a KV read) have results too: whatever the last run kept is shown. */}
        {step.nodeType === KNOWLEDGE_NODE_TYPE && (
          <span className="wfb-data-note">{t(`knowledge:node.outputs.${knowledgeOperationOf(step.config)}`)}</span>
        )}
        {isTask || step.nodeType === NODE_TYPE.transform || step.nodeType === FILE_DATA_NODE_TYPE || step.nodeType === KV_NODE_TYPE || step.nodeType === KNOWLEDGE_NODE_TYPE
          || sample.results.get(step.tempId)?.outputData != null
          ? (
            <StepDataView
              stepKey={null}
              resultFields={jobSchema?.resultFields}
              stepRun={sample.results.get(step.tempId)}
              sampleState={sample.state}
              view={outputView}
              engine={!isTask}
            />
          )
          : step.nodeType === NODE_TYPE.waitForEvent
            ? <span className="wfb-data-note">{t('panel.outputs.event')}</span>
            : step.nodeType === NODE_TYPE.subWorkflow
            ? <span className="wfb-data-note">{t('panel.outputs.subWorkflow')}</span>
            : step.nodeType === NODE_TYPE.agent
            ? <span className="wfb-data-note">{t('panel.outputs.agent')}</span>
            : step.nodeType === NODE_TYPE.forEach
            ? <span className="wfb-data-note">{t('panel.outputs.forEach')}</span>
            : step.nodeType === NODE_TYPE.tryCatch
            ? <span className="wfb-data-note">{t('panel.outputs.tryCatch')}</span>
            : step.nodeType === NODE_TYPE.approval
            ? <span className="wfb-data-note">{t('panel.outputs.approval')}</span>
            : <span className="wfb-data-note">{t('panel.outputs.none')}</span>}
      </NodeDataColumn>
    </div>
  )
}

export default StepConfigPanel
