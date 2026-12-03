import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import Icon from '../../../components/Icon'
import Select from '../../../components/Select'
import workflowService from '../../../services/workflowService'
import InputEditor from './InputEditor'
import { schemaFields } from './inputSchema'
import { useWorkflow } from '../workflowLookup'
import { schemaOfVersion, versionsOf } from '../subWorkflows'

/**
 * The workflow a SubWorkflow step runs, which version, and the input of the run it starts. The
 * input is edited like a Task's, with the fields of that version's input schema.
 */
function SubWorkflowEditor({ step, workflowId, onChange, context }) {
  const config = step.config ?? {}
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
    const clean = { ...next }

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

      <InputEditor
        text={step.inputText}
        onChange={text => onChange({ inputText: text })}
        context={context}
        schemaFields={fields}
        emptyNote={schema ? 'Nothing yet: the run starts with an empty input. Add the fields of its input schema.' : 'Nothing yet: the run starts with an empty input.'}
        title="Input of the run"
        hint="The input of the run it starts, checked against that workflow's input schema."
      />
      {schema?.required?.length > 0 && (
        <span className="wfb-hint">Required by its input schema: {schema.required.join(', ')}. A run whose input does not fit fails the step.</span>
      )}

      <span className="wfb-hint">
        The step&apos;s result is the results of that run&apos;s last steps, by key: <code>{`{{ steps.${step.key || 'key'}.result.<key> }}`}</code>.
      </span>
    </>
  )
}

export default SubWorkflowEditor
