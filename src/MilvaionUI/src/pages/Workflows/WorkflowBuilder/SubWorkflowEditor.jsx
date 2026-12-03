import { useContext, useEffect, useMemo, useState } from 'react'
import { FieldsContext } from './stepFields'
import { Link } from 'react-router-dom'
import Icon from '../../../components/Icon'
import Select from '../../../components/Select'
import workflowService from '../../../services/workflowService'
import InputEditor from './InputEditor'
import { TemplateInput } from './ExpressionField'
import useExpressionPreview from './useExpressionPreview'
import { MAX_CONCURRENCY, NODE_TYPE } from './workflowDoc'
import { schemaFields } from './inputSchema'
import { useWorkflow } from '../workflowLookup'
import { itemsSummary, schemaOfVersion, versionsOf } from '../subWorkflows'

/**
 * The list of a ForEach, evaluated against the last run: how many items, and the first one, which
 * stands in for `item` in the input.
 */
function ItemsField({ step, config, context, onConfig, onItemSample }) {
  // The list is read before there is an item: its picker offers no item or index.
  const sources = useContext(FieldsContext)
  const withoutItem = useMemo(() => sources.filter(source => !source.isItem), [sources])
  const items = typeof config.items === 'string' ? config.items : ''
  const contextJson = useMemo(() => context && items.trim() ? JSON.stringify({ ...context, missing: undefined }) : null, [context, items])
  const preview = useExpressionPreview(items, contextJson)
  // Without a last run there is nothing to evaluate against.
  const summary = itemsSummary(items, context ? preview : null)

  useEffect(() => {
    onItemSample(summary.first)
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [JSON.stringify(summary.first ?? null)])

  return (
    <>
      <div className="wfb-field">
        <label>Items</label>
        <FieldsContext.Provider value={withoutItem}>
          <TemplateInput
            value={items}
            onChange={value => onConfig({ ...config, items: value })}
            context={null}
            placeholder="{{ steps.load.result.orders }}"
            ariaLabel="Items"
          />
        </FieldsContext.Provider>
        <span className={`wfb-hint${summary.problem ? ' wfb-hint--problem' : ''}`}>{summary.text}</span>
      </div>

      <div className="wfb-field">
        <label htmlFor={`concurrency-${step.tempId}`}>At a time</label>
        <input
          id={`concurrency-${step.tempId}`}
          className="wfb-input"
          type="number"
          min={1}
          max={MAX_CONCURRENCY}
          value={config.concurrency ?? 5}
          onChange={e => onConfig({ ...config, concurrency: e.target.value === '' ? 5 : Number(e.target.value) })}
        />
        <span className="wfb-hint">How many runs of items may be active at once, 1 to {MAX_CONCURRENCY}; the next item starts when one ends.</span>
      </div>
    </>
  )
}

/**
 * The workflow a SubWorkflow or ForEach step runs, which version, and the input of the run it
 * starts: once, or once for every item. The input is edited like a Task's, with the fields of
 * that version's input schema; in a ForEach it also reads `item` and `index`.
 */
function SubWorkflowEditor({ step, workflowId, onChange, context, itemContext = context, onItemSample = () => {} }) {
  const config = step.config ?? {}
  const forEach = step.nodeType === NODE_TYPE.forEach
  const [workflows, setWorkflows] = useState(null)
  const target = useWorkflow(config.workflowId || null)

  useEffect(() => {
    let active = true

    workflowService.getAll({ rowCount: 1000 })
      .then(r => { if (active) setWorkflows((r?.data ?? []).filter(w => w.id !== workflowId).sort((a, b) => a.name.localeCompare(b.name))) })
      .catch(() => { if (active) setWorkflows([]) })

    return () => { active = false }
  }, [workflowId])

  const setConfig = (next) => {
    // A ForEach keeps its list and concurrency when another workflow is picked.
    const clean = forEach ? { items: config.items ?? '', concurrency: config.concurrency ?? 5, ...next } : { ...next }

    if (clean.version == null) delete clean.version

    onChange({ config: clean })
  }

  const schema = schemaOfVersion(target, config.version ?? null)
  const fields = schemaFields(schema)
  const known = workflows?.some(w => w.id === config.workflowId)

  return (
    <>
      <div className="wfb-field">
        <label htmlFor={`subworkflow-${step.tempId}`}>Workflow</label>
        <Select
          id={`subworkflow-${step.tempId}`}
          className="wfb-select"
          value={config.workflowId || ''}
          onChange={e => setConfig({ workflowId: e.target.value })}
          aria-label="Workflow to run"
        >
          <option value="">— Select a workflow —</option>
          {config.workflowId && !known && workflows && <option value={config.workflowId}>{target?.name ?? 'A workflow that cannot be listed'}</option>}
          {(workflows ?? []).map(w => (
            <option key={w.id} value={w.id}>{w.name}{w.isActive ? '' : ' (inactive)'}</option>
          ))}
        </Select>
        {workflows === null && <span className="wfb-hint">Loading the workflows…</span>}
        {target && !target.isActive && <span className="wfb-hint wfb-hint--problem">This workflow is not active: the step fails when it starts.</span>}
        {target === null && config.workflowId && <span className="wfb-hint wfb-hint--problem">This workflow cannot be read; it may have been deleted.</span>}
        {target && (
          <Link className="wfb-hint" to={`/workflows/${target.id}`} target="_blank" rel="noreferrer">
            <Icon name="open_in_new" size={12} /> Open {target.name}
          </Link>
        )}
      </div>

      {config.workflowId && (
        <div className="wfb-field">
          <label htmlFor={`subworkflow-version-${step.tempId}`}>Version</label>
          <Select
            id={`subworkflow-version-${step.tempId}`}
            className="wfb-select"
            value={config.version == null ? '' : String(config.version)}
            onChange={e => setConfig({ ...config, version: e.target.value === '' ? null : Number(e.target.value) })}
            aria-label="Version to run"
          >
            <option value="">The published version when the step starts{target ? ` (now v${target.version})` : ''}</option>
            {versionsOf(target).map(v => <option key={v} value={v}>Version {v}{v === target?.version ? ' (published)' : ''}</option>)}
            {config.version != null && !versionsOf(target).includes(config.version) && <option value={config.version}>Version {config.version}</option>}
          </Select>
          <span className="wfb-hint">
            A fixed version keeps running as it is when the workflow changes. The run has the timeout and overlap policy of that workflow.
          </span>
        </div>
      )}

      {forEach && <ItemsField step={step} config={config} context={context} onConfig={setConfig} onItemSample={onItemSample} />}

      <InputEditor
        text={step.inputText}
        onChange={text => onChange({ inputText: text })}
        context={forEach ? itemContext : context}
        schemaFields={fields}
        emptyNote={forEach
          ? 'Nothing yet: an item that is an object is the input itself, any other item is given as { "item": … }.'
          : schema ? 'Nothing yet: the run starts with an empty input. Add the fields of its input schema.' : 'Nothing yet: the run starts with an empty input.'}
        title={forEach ? 'Input of each run' : 'Input of the run'}
        hint={forEach
          ? "The input of the run of each item, checked against that workflow's input schema. It reads the item as {{ item }} and its position, from 0, as {{ index }}."
          : "The input of the run it starts, checked against that workflow's input schema."}
      />
      {schema?.required?.length > 0 && (
        <span className="wfb-hint">Required by its input schema: {schema.required.join(', ')}. A run whose input does not fit fails the step.</span>
      )}

      <span className="wfb-hint">
        {forEach
          ? <>The step&apos;s result is a list with every item&apos;s result, in order: <code>{`{{ steps.${step.key || 'key'}.result[0] }}`}</code>.</>
          : <>The step&apos;s result is the results of that run&apos;s last steps, by key: <code>{`{{ steps.${step.key || 'key'}.result.<key> }}`}</code>.</>}
      </span>
    </>
  )
}

export default SubWorkflowEditor
