import { useEffect, useState } from 'react'
import { Trans, useTranslation } from 'react-i18next'
import Icon from '../../../components/Icon'
import InfoTip from '../../../components/InfoTip'
import Select from '../../../components/Select'
import JobSelect from '../../../components/JobSelect'
import aiConnectionService from '../../../services/aiConnectionService'
import workflowService from '../../../services/workflowService'
import InputEditor from './InputEditor'
import KnowledgeBasePicker from './KnowledgeBasePicker'
import {
  KNOWLEDGE_TOP_K, LIMITS, MEMORY_DEFAULTS, MEMORY_LIMITS, defaultMemory, knowledgeToolDescription, needsDecision,
  newKnowledgeTool, normalizeAgentConfig, toolNameFrom, toolNames, withDecision,
} from '../agents'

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

// Keys of agent.kinds, by the kind of a tool.
const kindKey = { Job: 'job', Workflow: 'workflow', Mcp: 'mcp', KnowledgeBase: 'knowledgeBase' }
const kindIcon = { Job: 'work', Workflow: 'account_tree', Mcp: 'hub', KnowledgeBase: 'menu_book' }

/** Headers of an MCP server as `Name: value` lines, and back. */
const headersText = (headers) => Object.entries(headers ?? {}).map(([k, v]) => `${k}: ${v}`).join('\n')
const headersFrom = (text) => {
  const entries = text.split('\n').map(line => line.split(/:(.*)/s)).filter(([k, v]) => k?.trim() && v !== undefined).map(([k, v]) => [k.trim(), v.trim()])

  return entries.length > 0 ? Object.fromEntries(entries) : null
}

const OTHER = '__other__'

/** The address of an MCP server: one of the allowed servers, or typed when there is no list or it is another one. */
function McpAddress({ url, servers, onChange }) {
  const { t } = useTranslation('builder')
  const listed = servers.includes(url ?? '')
  // Typed: picked "Another address", or an address that is not on the list (the list may arrive after the step).
  const [another, setAnother] = useState(false)
  const typing = another || (!!url && !listed)

  if (servers.length === 0) {
    return (
      <>
        <input data-tour="agent.mcp-address" data-field-drop="off" className="wfb-input" value={url ?? ''} onChange={e => onChange(e.target.value)} placeholder="https://mcp.example.com" aria-label={t('agent.mcpAddress')} />
        <span className="wfb-hint">
          {t('agent.mcpAddressHint', { setting: 'FulowConfig:Agents:AllowedMcpServers', example: '{{secret:crm}}' })}
        </span>
      </>
    )
  }

  return (
    <>
      <Select
        data-tour="agent.mcp-server"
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
        aria-label={t('agent.mcpServer')}
      >
        <option value="">{t('agent.selectServer')}</option>
        {servers.map(s => <option key={s} value={s}>{s}</option>)}
        <option value={OTHER}>{t('agent.anotherAddress')}</option>
      </Select>
      {typing && <input data-tour="agent.mcp-address" data-field-drop="off" className="wfb-input" value={url ?? ''} onChange={e => onChange(e.target.value)} placeholder="https://mcp.example.com" aria-label={t('agent.mcpAddress')} />}
      <span className="wfb-hint">
        {typing && !servers.includes(url ?? '')
          ? t('agent.notAllowed', { setting: 'FulowConfig:Agents:AllowedMcpServers' })
          : t('agent.allowedHint', { example: '{{secret:crm}}' })}
      </span>
    </>
  )
}

function ToolCard({ tool, config, jobs, workflows, mcpServers, workflowId, onChange, onRemove, onDecision }) {
  const { t } = useTranslation('builder')
  const set = (field, value) => onChange({ ...tool, [field]: value })
  const names = toolNames(tool)
  const waits = names.length > 0 && names.every(n => needsDecision(config, n))
  const [toolsText, setToolsText] = useState((tool.mcpTools ?? []).join(', '))
  const [headers, setHeaders] = useState(headersText(tool.headers))

  return (
    <div className="wfb-agent-tool">
      <div className="wfb-agent-tool-head">
        <Icon name={kindIcon[tool.kind] ?? 'build'} size={15} />
        <span>{kindKey[tool.kind] ? t(`agent.kinds.${kindKey[tool.kind]}`) : tool.kind}</span>
        <button data-tour="agent.remove-tool" type="button" className="wfb-connection-remove" onClick={onRemove} title={t('agent.removeTool')} aria-label={t('agent.removeToolNamed', { name: tool.name })}>
          <Icon name="close" size={14} />
        </button>
      </div>

      {tool.kind === 'Job' && (
        <JobSelect
          data-tour="agent.tool-job"
          value={tool.id || ''}
          knownJobs={jobs}
          onChange={(id, job) => onChange({ ...tool, id, name: tool.name || toolNameFrom(job?.displayName) })}
          placeholder={t('agent.selectJob')}
        />
      )}

      {tool.kind === 'Workflow' && (
        <Select
          data-tour="agent.tool-workflow"
          className="wfb-select"
          value={tool.id || ''}
          onChange={e => {
            const w = workflows.find(x => x.id === e.target.value)
            onChange({ ...tool, id: e.target.value, name: tool.name || toolNameFrom(w?.name) })
          }}
          aria-label={t('agent.toolWorkflow')}
        >
          <option value="">{t('agent.selectWorkflow')}</option>
          {workflows.filter(w => w.id !== workflowId).map(w => <option key={w.id} value={w.id}>{w.exposeAsTool ? t('agent.exposedOption', { name: w.name }) : w.name}</option>)}
        </Select>
      )}

      {tool.kind === 'Mcp' && (
        <>
          <McpAddress url={tool.url} servers={mcpServers} onChange={url => set('url', url)} />
          <input
            data-tour="agent.mcp-tools"
            data-field-drop="off"
            className="wfb-input"
            value={toolsText}
            onChange={e => {
              setToolsText(e.target.value)
              set('mcpTools', e.target.value.split(',').map(t => t.trim()).filter(Boolean))
            }}
            placeholder="find_customer, get_order"
            aria-label={t('agent.mcpTools')}
          />
          <textarea
            data-tour="agent.mcp-headers"
            className="wfb-input wfb-agent-headers"
            rows={2}
            value={headers}
            onChange={e => {
              setHeaders(e.target.value)
              set('headers', headersFrom(e.target.value))
            }}
            placeholder={'Authorization: {{secret:crm}}'}
            aria-label={t('agent.mcpHeaders')}
            spellCheck={false}
          />
        </>
      )}

      {tool.kind === 'KnowledgeBase' && (
        <KnowledgeBasePicker tour="agent.tool-knowledge-base" value={tool.knowledgeBase} onChange={knowledgeBase => set('knowledgeBase', knowledgeBase)} />
      )}

      <div className="wfb-agent-tool-row">
        <label>
          {t('common:fields.name')}
          <input data-tour="agent.tool-name" data-field-drop="off" className="wfb-input" value={tool.name ?? ''} onChange={e => set('name', e.target.value)} maxLength={64} aria-label={t('agent.toolName')} />
        </label>
        <label className="wfb-check">
          <input data-tour="agent.tool-ask-before" type="checkbox" checked={waits} onChange={e => onDecision(names, e.target.checked)} disabled={names.length === 0} />
          {t('agent.askBefore')}
        </label>
      </div>
      {tool.kind === 'KnowledgeBase' && (
        <>
          <label className="wfb-agent-tool-field">
            <span><InfoTip text={t('agent.knowledge.descriptionHint')} />{t('agent.toolDescription')}</span>
            <input
              data-tour="agent.tool-description"
              data-field-drop="off"
              className="wfb-input"
              value={tool.description ?? ''}
              onChange={e => set('description', e.target.value || null)}
              placeholder={knowledgeToolDescription(tool)}
              aria-label={t('agent.toolDescription')}
            />
          </label>
          <label className="wfb-agent-tool-field">
            <span><InfoTip text={t('agent.knowledge.topKHint', { min: KNOWLEDGE_TOP_K.range[0], max: KNOWLEDGE_TOP_K.range[1] })} />{t('agent.knowledge.topK')}</span>
            <input
              data-tour="agent.tool-top-k"
              className="wfb-input"
              type="number"
              min={KNOWLEDGE_TOP_K.range[0]}
              max={KNOWLEDGE_TOP_K.range[1]}
              value={tool.topK ?? ''}
              placeholder={String(KNOWLEDGE_TOP_K.default)}
              onChange={e => set('topK', e.target.value === '' ? null : Number(e.target.value))}
              aria-label={t('agent.knowledge.topK')}
            />
          </label>
          {names.length > 0 && <span className="wfb-hint">{t('agent.knowledge.calledAs', { name: names[0] })}</span>}
        </>
      )}
      {tool.kind !== 'Mcp' && tool.kind !== 'KnowledgeBase' && (
        <input
          data-tour="agent.tool-description"
          data-field-drop="off"
          className="wfb-input"
          value={tool.description ?? ''}
          onChange={e => set('description', e.target.value || null)}
          placeholder={t('agent.toolDescriptionPlaceholder')}
          aria-label={t('agent.toolDescription')}
        />
      )}
      {tool.kind === 'Mcp' && names.length > 0 && <span className="wfb-hint">{t('agent.calledAs', { names: names.join(', ') })}</span>}
    </div>
  )
}

/**
 * The settings of an Agent step: the AI connection and model, the instructions, the input it
 * works on, the tools it may use and which calls wait for a decision, and its limits.
 */
function AgentEditor({ step, jobs = [], workflowId, onChange, context }) {
  const { t } = useTranslation('builder')
  // A step saved through the API may name a tool's kind by its number; every change stores the name.
  const config = normalizeAgentConfig(step.config ?? {})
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

  // A new step starts with the project's default connection.
  const fallback = connections.find(c => c.isDefault && c.isEnabled)?.name

  useEffect(() => {
    if (fallback && !config.connection) setConfig({ ...config, connection: fallback })
    // Once, when the list is there; a step keeps what was chosen for it.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [fallback])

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
    tools: [...tools, kind === 'Mcp'
      ? { kind, name: toolNameFrom('server', tools.map(t => t.name)), url: '', mcpTools: [] }
      : kind === 'KnowledgeBase' ? newKnowledgeTool(tools.flatMap(toolNames)) : { kind, name: '', id: '' }],
  })

  const memory = config.memory && typeof config.memory === 'object' ? config.memory : null
  // An emptied number is left out, so the default applies, as set() does for the limits.
  const setMemory = (changes) => {
    const next = { ...memory, ...changes }

    for (const [field, value] of Object.entries(changes)) if (value == null) delete next[field]

    setConfig({ ...config, memory: next })
  }
  const toggleMemory = (on) => {
    const next = { ...config }

    if (on) next.memory = defaultMemory()
    else delete next.memory

    setConfig(next)
  }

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
        <label htmlFor={`agent-connection-${step.tempId}`}>{t('agent.connection')}</label>
        <Select data-tour="agent.connection" id={`agent-connection-${step.tempId}`} className="wfb-select" value={config.connection ?? ''} onChange={e => set('connection', e.target.value)} aria-label={t('agent.connection')}>
          <option value="">{t('agent.selectConnection')}</option>
          {config.connection && !connection && <option value={config.connection}>{t('agent.notFoundOption', { name: config.connection })}</option>}
          {connections.map(c => <option key={c.id} value={c.name}>{c.isEnabled ? c.name : t('agent.disabledOption', { name: c.name })}</option>)}
        </Select>
        {connection && !connection.isEnabled && <span className="wfb-hint wfb-hint--problem">{t('agent.connectionDisabled')}</span>}
        {connections.length === 0 && <span className="wfb-hint">{t('agent.noConnections')}</span>}
      </div>

      <div className="wfb-field">
        <label htmlFor={`agent-model-${step.tempId}`}>{t('agent.model')}</label>
        <Select data-tour="agent.model" id={`agent-model-${step.tempId}`} className="wfb-select" value={config.model ?? ''} onChange={e => set('model', e.target.value)} aria-label={t('agent.model')}>
          <option value="">{connection?.defaultModel ? t('agent.defaultModelNamed', { model: connection.defaultModel }) : t('agent.defaultModel')}</option>
          {config.model && !models.includes(config.model) && <option value={config.model}>{config.model}</option>}
          {models.map(m => <option key={m} value={m}>{m}</option>)}
        </Select>
      </div>

      <div className="wfb-field">
        <label htmlFor={`agent-instructions-${step.tempId}`}><InfoTip text={t('agent.instructionsHint')} />{t('agent.instructions')}</label>
        <textarea
          data-tour="agent.instructions"
          data-field-drop="off"
          id={`agent-instructions-${step.tempId}`}
          className="wfb-input wfb-agent-instructions"
          rows={6}
          value={config.instructions ?? ''}
          onChange={e => set('instructions', e.target.value)}
          placeholder={t('agent.instructionsPlaceholder')}
          spellCheck
        />
        {(config.instructions ?? '').includes('{{') && <span className="wfb-hint wfb-hint--problem">{t('agent.instructionsHint')}</span>}
      </div>

      <InputEditor
        text={step.inputText}
        onChange={text => onChange({ inputText: text })}
        context={context}
        title={t('input.title')}
        hint={t('agent.inputHint')}
        emptyNote={t('agent.inputEmpty')}
      />

      <div className="wfb-field">
        <label><InfoTip text={t('agent.toolsHint')} />{t('agent.tools')}</label>
        {tools.length === 0 && <span className="wfb-hint">{t('agent.noTools')}</span>}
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
          <button data-tour="agent.add-job" type="button" className="wfb-btn-xs" onClick={() => addTool('Job')}><Icon name="add" size={13} /> {t('agent.kinds.job')}</button>
          <button data-tour="agent.add-workflow" type="button" className="wfb-btn-xs" onClick={() => addTool('Workflow')}><Icon name="add" size={13} /> {t('agent.kinds.workflow')}</button>
          <button data-tour="agent.add-mcp" type="button" className="wfb-btn-xs" onClick={() => addTool('Mcp')}><Icon name="add" size={13} /> {t('agent.kinds.mcp')}</button>
          <button data-tour="agent.add-knowledge-base" type="button" className="wfb-btn-xs" onClick={() => addTool('KnowledgeBase')}><Icon name="add" size={13} /> {t('agent.kinds.knowledgeBase')}</button>
        </div>
      </div>

      <div className="wfb-field">
        <label><InfoTip text={t('agent.decisionsHint')} />{t('agent.decisions')}</label>
        <label className="wfb-check mv-switch">
          <input data-tour="agent.approve-every-call" type="radio" name={`approve-${step.tempId}`} checked={everyCall} onChange={() => { const next = { ...config }; delete next.approveTools; setConfig(next) }} />
          {t('agent.everyCall')}
        </label>
        <label className="wfb-check mv-switch">
          <input data-tour="agent.approve-marked-calls" type="radio" name={`approve-${step.tempId}`} checked={!everyCall} onChange={() => setConfig({ ...config, approveTools: tools.flatMap(toolNames) })} />
          {t('agent.markedCalls', { option: t('agent.askBefore') })}
        </label>
        {!everyCall && (config.approveTools?.length ?? 0) === 0 && <span className="wfb-hint">{t('agent.noCallWaits')}</span>}
      </div>

      <div className="wfb-field">
        <label className="wfb-check mv-switch">
          <input data-tour="agent.memory" type="checkbox" checked={!!memory} onChange={e => toggleMemory(e.target.checked)} />
          <InfoTip text={t('agent.memory.toggleHint')} />
          {t('agent.memory.toggle')}
        </label>
        {memory && (
          <div className="wfb-policy">
            <label>
              <span><InfoTip text={t('agent.memory.keyFieldHint')} />{t('agent.memory.keyField')}</span>
              <input
                data-tour="agent.memory-key"
                data-field-drop="off"
                className="wfb-input"
                value={memory.keyField ?? ''}
                onChange={e => setMemory({ keyField: e.target.value })}
                placeholder="sessionId"
                maxLength={64}
                spellCheck={false}
                aria-label={t('agent.memory.keyField')}
              />
            </label>
            {[['maxMessages', 'agent.memory.maxMessages', 'agent.memory.maxMessagesHint', 'agent.memory-messages'], ['ttlDays', 'agent.memory.ttlDays', 'agent.memory.ttlDaysHint', 'agent.memory-days']].map(([field, label, hint, tour]) => (
              <label key={field}>
                <span><InfoTip text={t(hint, { min: MEMORY_LIMITS[field][0], max: MEMORY_LIMITS[field][1] })} />{t(label)}</span>
                <input
                  data-tour={tour}
                  className="wfb-input"
                  type="number"
                  min={MEMORY_LIMITS[field][0]}
                  max={MEMORY_LIMITS[field][1]}
                  value={memory[field] ?? ''}
                  placeholder={String(MEMORY_DEFAULTS[field])}
                  onChange={e => setMemory({ [field]: e.target.value === '' ? null : Number(e.target.value) })}
                  aria-label={t(label)}
                />
              </label>
            ))}
          </div>
        )}
      </div>

      <div className="wfb-field">
        <label><InfoTip text={t('agent.limitsHint')} />{t('agent.limits')}</label>
        <div className="wfb-policy">
          {[['maxTurns', 10, 'agent.max-turns'], ['maxTokens', 100000, 'agent.max-tokens'], ['maxOutputTokens', 4096, 'agent.max-output-tokens']].map(([field, fallback, tour]) => (
            <label key={field}>
              {t(`agent.limitLabels.${field}`)}
              <input
                data-tour={tour}
                className="wfb-input"
                type="number"
                min={LIMITS[field][0]}
                max={LIMITS[field][1]}
                value={config[field] ?? ''}
                placeholder={String(fallback)}
                onChange={e => set(field, e.target.value === '' ? null : Number(e.target.value))}
              />
            </label>
          ))}
        </div>
      </div>

      <span className="wfb-hint">
        <Trans
          t={t}
          i18nKey="agent.result"
          components={{ expression: <code>{`{{ steps.${step.key || 'key'}.result.text }}`}</code>, json: <code>result.json</code> }}
        />
      </span>
    </>
  )
}

export default AgentEditor
