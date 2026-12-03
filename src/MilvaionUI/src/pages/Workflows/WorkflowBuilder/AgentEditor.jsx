import { useEffect, useState } from 'react'
import Icon from '../../../components/Icon'
import Select from '../../../components/Select'
import JobSelect from '../../../components/JobSelect'
import aiConnectionService from '../../../services/aiConnectionService'
import workflowService from '../../../services/workflowService'
import InputEditor from './InputEditor'
import { LIMITS, needsDecision, toolNameFrom, toolNames, withDecision } from '../agents'

// Asked once per page.
let connectionsRequest = null
let workflowsRequest = null
let mcpServersRequest = null

const loadConnections = () => (connectionsRequest ??= aiConnectionService.getAll()
  .then(r => r?.data ?? [])
  .catch(() => []))

// Without the permission to edit workflows, or on an older API, there is no list: the address is typed.
const loadMcpServers = () => (mcpServersRequest ??= workflowService.getAllowedMcpServers()
  .then(r => (Array.isArray(r?.data) ? r.data : []))
  .catch(() => []))

const loadWorkflows = () => (workflowsRequest ??= workflowService.getAll({ rowCount: 1000 })
  .then(r => (r?.data ?? []).sort((a, b) => a.name.localeCompare(b.name)))
  .catch(() => []))

const kindLabel = { Job: 'Job', Workflow: 'Workflow', Mcp: 'MCP server' }
const kindIcon = { Job: 'work', Workflow: 'account_tree', Mcp: 'hub' }

/** Headers of an MCP server as `Name: value` lines, and back. */
const headersText = (headers) => Object.entries(headers ?? {}).map(([k, v]) => `${k}: ${v}`).join('\n')
const headersFrom = (text) => {
  const entries = text.split('\n').map(line => line.split(/:(.*)/s)).filter(([k, v]) => k?.trim() && v !== undefined).map(([k, v]) => [k.trim(), v.trim()])

  return entries.length > 0 ? Object.fromEntries(entries) : null
}

const OTHER = '__other__'

/** The address of an MCP server: one of the allowed servers, or typed when there is no list or it is another one. */
function McpAddress({ url, servers, onChange }) {
  const listed = servers.includes(url ?? '')
  // Typed: picked "Another address", or an address that is not on the list (the list may arrive after the step).
  const [another, setAnother] = useState(false)
  const typing = another || (!!url && !listed)

  if (servers.length === 0) {
    return (
      <>
        <input className="wfb-input" value={url ?? ''} onChange={e => onChange(e.target.value)} placeholder="https://mcp.example.com" aria-label="MCP server address" />
        <span className="wfb-hint">
          Only servers the API allows (MilvaionConfig:Agents:AllowedMcpServers) are called. A header value may be a secret reference such as {'{{secret:crm}}'}; it never reaches the model.
        </span>
      </>
    )
  }

  return (
    <>
      <Select
        className="wfb-select"
        value={typing ? OTHER : url ?? ''}
        onChange={e => {
          if (e.target.value === OTHER) {
            setAnother(true)
            return
          }

          setAnother(false)
          onChange(e.target.value)
        }}
        aria-label="MCP server"
      >
        <option value="">— Select an allowed server —</option>
        {servers.map(s => <option key={s} value={s}>{s}</option>)}
        <option value={OTHER}>Another address…</option>
      </Select>
      {typing && <input className="wfb-input" value={url ?? ''} onChange={e => onChange(e.target.value)} placeholder="https://mcp.example.com" aria-label="MCP server address" />}
      <span className="wfb-hint">
        {typing && !servers.includes(url ?? '')
          ? 'This address is not on the list the API allows, so calls to it fail unless it is added to MilvaionConfig:Agents:AllowedMcpServers.'
          : 'The servers the API allows. A header value may be a secret reference such as {{secret:crm}}; it never reaches the model.'}
      </span>
    </>
  )
}

function ToolCard({ tool, config, jobs, workflows, mcpServers, workflowId, onChange, onRemove, onDecision }) {
  const set = (field, value) => onChange({ ...tool, [field]: value })
  const names = toolNames(tool)
  const waits = names.length > 0 && names.every(n => needsDecision(config, n))
  const [toolsText, setToolsText] = useState((tool.mcpTools ?? []).join(', '))
  const [headers, setHeaders] = useState(headersText(tool.headers))

  return (
    <div className="wfb-agent-tool">
      <div className="wfb-agent-tool-head">
        <Icon name={kindIcon[tool.kind] ?? 'build'} size={15} />
        <span>{kindLabel[tool.kind] ?? tool.kind}</span>
        <button type="button" className="wfb-connection-remove" onClick={onRemove} title="Remove this tool" aria-label={`Remove the tool ${tool.name}`}>
          <Icon name="close" size={14} />
        </button>
      </div>

      {tool.kind === 'Job' && (
        <JobSelect
          value={tool.id || ''}
          knownJobs={jobs}
          onChange={(id, job) => onChange({ ...tool, id, name: tool.name || toolNameFrom(job?.displayName) })}
          placeholder="— Select the job —"
        />
      )}

      {tool.kind === 'Workflow' && (
        <Select
          className="wfb-select"
          value={tool.id || ''}
          onChange={e => {
            const w = workflows.find(x => x.id === e.target.value)
            onChange({ ...tool, id: e.target.value, name: tool.name || toolNameFrom(w?.name) })
          }}
          aria-label="Workflow of the tool"
        >
          <option value="">— Select the workflow —</option>
          {workflows.filter(w => w.id !== workflowId).map(w => <option key={w.id} value={w.id}>{w.name}{w.exposeAsTool ? ' (exposed as a tool)' : ''}</option>)}
        </Select>
      )}

      {tool.kind === 'Mcp' && (
        <>
          <McpAddress url={tool.url} servers={mcpServers} onChange={url => set('url', url)} />
          <input
            className="wfb-input"
            value={toolsText}
            onChange={e => {
              setToolsText(e.target.value)
              set('mcpTools', e.target.value.split(',').map(t => t.trim()).filter(Boolean))
            }}
            placeholder="find_customer, get_order"
            aria-label="Tools of the MCP server"
          />
          <textarea
            className="wfb-input wfb-agent-headers"
            rows={2}
            value={headers}
            onChange={e => {
              setHeaders(e.target.value)
              set('headers', headersFrom(e.target.value))
            }}
            placeholder={'Authorization: {{secret:crm}}'}
            aria-label="Headers of the MCP server"
            spellCheck={false}
          />
        </>
      )}

      <div className="wfb-agent-tool-row">
        <label>
          Name
          <input className="wfb-input" value={tool.name ?? ''} onChange={e => set('name', e.target.value)} maxLength={64} aria-label="Tool name" />
        </label>
        <label className="wfb-check">
          <input type="checkbox" checked={waits} onChange={e => onDecision(names, e.target.checked)} disabled={names.length === 0} />
          Ask before a call
        </label>
      </div>
      {tool.kind !== 'Mcp' && (
        <input
          className="wfb-input"
          value={tool.description ?? ''}
          onChange={e => set('description', e.target.value || null)}
          placeholder="What it does, for the model (optional)"
          aria-label="Tool description"
        />
      )}
      {tool.kind === 'Mcp' && names.length > 0 && <span className="wfb-hint">The model calls them {names.join(', ')}.</span>}
    </div>
  )
}

/**
 * The settings of an Agent step: the AI connection and model, the instructions, the input it
 * works on, the tools it may use and which calls wait for a decision, and its limits.
 */
function AgentEditor({ step, jobs = [], workflowId, onChange, context }) {
  const config = step.config ?? {}
  const [connections, setConnections] = useState([])
  const [workflows, setWorkflows] = useState([])
  const [mcpServers, setMcpServers] = useState([])

  useEffect(() => {
    let active = true

    loadConnections().then(list => active && setConnections(list))
    loadWorkflows().then(list => active && setWorkflows(list))
    loadMcpServers().then(list => active && setMcpServers(list))

    return () => { active = false }
  }, [])

  const setConfig = (next) => onChange({ config: next })
  const set = (field, value) => {
    const next = { ...config, [field]: value }

    if (value === '' || value == null) delete next[field]

    setConfig(next)
  }

  const tools = Array.isArray(config.tools) ? config.tools : []
  const connection = connections.find(c => c.name === config.connection)
  const models = connection?.models?.length ? connection.models : []
  const everyCall = config.approveTools == null

  const addTool = (kind) => setConfig({
    ...config,
    tools: [...tools, kind === 'Mcp' ? { kind, name: toolNameFrom('server', tools.map(t => t.name)), url: '', mcpTools: [] } : { kind, name: '', id: '' }],
  })

  const changeTool = (index, tool) => {
    const before = toolNames(tools[index])
    const after = toolNames(tool)
    let next = { ...config, tools: tools.map((t, i) => i === index ? tool : t) }

    // A renamed tool keeps its decision.
    if (config.approveTools && before.join() !== after.join()) {
      const waited = before.some(n => config.approveTools.includes(n))
      next = { ...next, approveTools: config.approveTools.filter(n => !before.includes(n)).concat(waited ? after : []) }
    }

    setConfig(next)
  }

  const removeTool = (index) => {
    const gone = toolNames(tools[index])

    setConfig({
      ...config,
      tools: tools.filter((_, i) => i !== index),
      ...(config.approveTools ? { approveTools: config.approveTools.filter(n => !gone.includes(n)) } : {}),
    })
  }

  return (
    <>
      <div className="wfb-field">
        <label htmlFor={`agent-connection-${step.tempId}`}>AI connection</label>
        <Select id={`agent-connection-${step.tempId}`} className="wfb-select" value={config.connection ?? ''} onChange={e => set('connection', e.target.value)} aria-label="AI connection">
          <option value="">— Select a connection —</option>
          {config.connection && !connection && <option value={config.connection}>{config.connection} (not found)</option>}
          {connections.map(c => <option key={c.id} value={c.name}>{c.name}{c.isEnabled ? '' : ' (disabled)'}</option>)}
        </Select>
        {connection && !connection.isEnabled && <span className="wfb-hint wfb-hint--problem">This connection is disabled: the step fails.</span>}
        {connections.length === 0 && <span className="wfb-hint">No AI connection can be listed. Add one under AI Connections, or type its name in the JSON of the step.</span>}
      </div>

      <div className="wfb-field">
        <label htmlFor={`agent-model-${step.tempId}`}>Model</label>
        <Select id={`agent-model-${step.tempId}`} className="wfb-select" value={config.model ?? ''} onChange={e => set('model', e.target.value)} aria-label="Model">
          <option value="">The connection&apos;s default{connection?.defaultModel ? ` (${connection.defaultModel})` : ''}</option>
          {config.model && !models.includes(config.model) && <option value={config.model}>{config.model}</option>}
          {models.map(m => <option key={m} value={m}>{m}</option>)}
        </Select>
      </div>

      <div className="wfb-field">
        <label htmlFor={`agent-instructions-${step.tempId}`}>Instructions</label>
        <textarea
          id={`agent-instructions-${step.tempId}`}
          className="wfb-input wfb-agent-instructions"
          rows={6}
          value={config.instructions ?? ''}
          onChange={e => set('instructions', e.target.value)}
          placeholder="Check the orders in the input and refund the duplicates."
          spellCheck
        />
        <span className={`wfb-hint${(config.instructions ?? '').includes('{{') ? ' wfb-hint--problem' : ''}`}>
          Fixed text: no expressions or secret references, so that no step&apos;s output becomes an instruction. Data goes into the input below.
        </span>
      </div>

      <InputEditor
        text={step.inputText}
        onChange={text => onChange({ inputText: text })}
        context={context}
        title="Input"
        hint="Evaluated once, when the step starts, and given to the model as data, not as instructions."
        emptyNote="Nothing yet: the model gets no data. Add the fields it should work on."
      />

      <div className="wfb-field">
        <label>Tools</label>
        {tools.length === 0 && <span className="wfb-hint">No tools: the model only answers.</span>}
        {tools.map((tool, index) => (
          <ToolCard
            key={index}
            tool={tool}
            config={config}
            jobs={jobs}
            workflows={workflows}
            mcpServers={mcpServers}
            workflowId={workflowId}
            onChange={t => changeTool(index, t)}
            onRemove={() => removeTool(index)}
            onDecision={(names, wait) => setConfig(withDecision(config, names, wait))}
          />
        ))}
        <div className="wfb-input-add">
          <button type="button" className="wfb-btn-xs" onClick={() => addTool('Job')}><Icon name="add" size={13} /> Job</button>
          <button type="button" className="wfb-btn-xs" onClick={() => addTool('Workflow')}><Icon name="add" size={13} /> Workflow</button>
          <button type="button" className="wfb-btn-xs" onClick={() => addTool('Mcp')}><Icon name="add" size={13} /> MCP server</button>
        </div>
        <span className="wfb-hint">
          A job tool starts an occurrence with the model&apos;s arguments as its data; a workflow tool starts a run with them as its input.
        </span>
      </div>

      <div className="wfb-field">
        <label>Decisions</label>
        <label className="wfb-check">
          <input type="radio" name={`approve-${step.tempId}`} checked={everyCall} onChange={() => { const next = { ...config }; delete next.approveTools; setConfig(next) }} />
          Every tool call waits for a decision
        </label>
        <label className="wfb-check">
          <input type="radio" name={`approve-${step.tempId}`} checked={!everyCall} onChange={() => setConfig({ ...config, approveTools: tools.flatMap(toolNames) })} />
          Only the calls of tools marked &quot;Ask before a call&quot;
        </label>
        <span className="wfb-hint">
          A call that waits is shown on the run page; someone who may trigger workflows approves or refuses it.
          {!everyCall && (config.approveTools?.length ?? 0) === 0 && ' Now no call waits: the model runs every tool on its own.'}
        </span>
      </div>

      <div className="wfb-field">
        <label>Limits</label>
        <div className="wfb-policy">
          {[['maxTurns', 'Turns', 10], ['maxTokens', 'Tokens in all', 100000], ['maxOutputTokens', 'Tokens per answer', 4096]].map(([field, label, fallback]) => (
            <label key={field}>
              {label}
              <input
                className="wfb-input"
                type="number"
                min={LIMITS[field][0]}
                max={LIMITS[field][1]}
                value={config[field] ?? fallback}
                onChange={e => set(field, e.target.value === '' ? null : Number(e.target.value))}
              />
            </label>
          ))}
        </div>
        <span className="wfb-hint">The step fails when the model needs more turns or tokens than this.</span>
      </div>

      <span className="wfb-hint">
        The answer is the step&apos;s result: <code>{`{{ steps.${step.key || 'key'}.result.text }}`}</code>, and <code>result.json</code> when it is JSON.
      </span>
    </>
  )
}

export default AgentEditor
