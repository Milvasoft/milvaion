import { memo, useEffect, useRef } from 'react'
import { Handle, Position, useUpdateNodeInternals } from '@xyflow/react'
import { useTranslation } from 'react-i18next'
import Icon from '../../../components/Icon'
import ServiceLogo, { hasServiceLogo } from '../../../components/ServiceLogo'
import NodePorts from './NodePorts'
import { nodeTypeOf } from './nodeCatalog'
import { isSingleExpression } from './expressions'
import { NODE_TYPE, canBeDisabled, isBranching, runsWorkflow, switchCases } from './workflowDoc'
import { RunStatusBadge, RunMetaRow, BranchLabels } from './NodeRunParts'
import { isWaitingNode } from '../approvals'
import { useWorkflow } from '../workflowLookup'
import { subWorkflowLabel } from '../subWorkflows'
import { inlineTaskOf } from './inlineTasks'
import { connectorCallOf } from './connectorSteps'
import { SQL_JOB_TYPE, sqlStepOf } from './inlineTasks'
import { knownAppTypes } from './useAppTypes'
import { transformProblem, transformSummary } from './transform'
import { kvProblem, kvSummary } from './kvNode'
import { fileDataProblem, fileDataSummary } from './fileDataNode'
import { knowledgeProblem, knowledgeSummary } from './knowledgeNode'

/** "sendMessage" as "Send message", for an action whose app has not loaded yet. */
const actionLabel = (name) => {
  const words = name.replace(/[_-]+/g, ' ').replace(/([a-z0-9])([A-Z])/g, '$1 $2').toLowerCase().trim()

  return words.charAt(0).toUpperCase() + words.slice(1)
}

/** The second line of the card: what the node does. */
function bodyOf(t, step, jobName, incomingCount, subWorkflowName, innerCount) {
  const config = step.config ?? {}
  // The steps inside a box: counted on the canvas being edited, read from the stored body elsewhere.
  const inside = innerCount ?? (Array.isArray(config.body?.steps) ? config.body.steps.length : 0)

  switch (step.nodeType) {
    case NODE_TYPE.condition: {
      const expression = typeof config.expression === 'string' ? config.expression.trim() : ''

      return expression ? { code: expression, invalid: !isSingleExpression(expression) } : { problem: t('flowNode.noExpression') }
    }

    // Its branches are the rows at the foot of the card.
    case NODE_TYPE.switch:
      return switchCases(step).length > 0 ? {} : { problem: t('flowNode.noCases') }

    case NODE_TYPE.merge:
      if (config.mode === 'any') return { text: t('flowNode.mergeAny') }
      if (config.mode === 'count') return { text: t('flowNode.mergeCount', { n: config.count ?? '?', count: incomingCount }) }

      return { text: incomingCount > 0 ? t('flowNode.mergeAll', { count: incomingCount }) : t('flowNode.mergeAllBranches') }

    case NODE_TYPE.delay:
      if (config.until != null) return { text: t('flowNode.until', { date: config.until }) }

      return { text: typeof config.seconds === 'string' ? t('flowNode.waitsExpression', { seconds: config.seconds }) : t('flowNode.waitsSeconds', { seconds: config.seconds ?? 0 }) }

    case NODE_TYPE.waitForEvent: {
      const name = typeof config.eventName === 'string' ? config.eventName.trim() : ''

      return name ? { code: config.correlation ? `${name} · ${config.correlation}` : name } : { problem: t('flowNode.noEvent') }
    }

    case NODE_TYPE.subWorkflow:
      return config.workflowId ? { text: subWorkflowLabel(config, subWorkflowName), strong: true } : { problem: t('flowNode.noWorkflow') }

    case NODE_TYPE.agent: {
      if (!config.connection) return { problem: t('flowNode.noConnection') }

      const tools = Array.isArray(config.tools) ? config.tools.length : 0

      return { text: [config.connection, config.model, t('flowNode.tools', { count: tools })].filter(Boolean).join(' · '), strong: true }
    }

    case NODE_TYPE.tryCatch:
      return inside > 0 ? { text: t('flowNode.tryCatch', { count: inside }) } : { problem: t('flowNode.emptyBox') }

    case NODE_TYPE.forEach: {
      if (config.body != null) {
        if (typeof config.items !== 'string' || !config.items.trim()) return { problem: t('flowNode.noList') }
        if (inside === 0) return { problem: t('flowNode.emptyBox') }

        return { text: `${t('flowNode.stepsInside', { count: inside })} · ${t('flowNode.atATime', { n: config.concurrency ?? 5 })}`, strong: true }
      }

      if (!config.workflowId) return { problem: t('flowNode.noWorkflow') }
      if (typeof config.items !== 'string' || !config.items.trim()) return { problem: t('flowNode.noList') }

      return { text: `${subWorkflowLabel(config, subWorkflowName)} · ${t('flowNode.atATime', { n: config.concurrency ?? 5 })}`, strong: true }
    }

    case NODE_TYPE.approval: {
      const title = typeof config.title === 'string' ? config.title.trim() : ''
      const roles = Array.isArray(config.approverRoles) ? config.approverRoles : []
      const who = roles.length > 0 ? roles.join(', ') : config.allowLinkDecision ? t('flowNode.anyoneWithLink') : null

      return title ? { text: who ? `${title} · ${who}` : title } : { problem: t('flowNode.noTitle') }
    }

    case NODE_TYPE.transform: {
      const summary = transformSummary(config)

      return summary && !transformProblem(config) ? { code: summary } : { problem: t('transform:flowNode.incomplete') }
    }

    case NODE_TYPE.kvStore: {
      const summary = kvSummary(config)

      return summary && !kvProblem(config) ? { code: summary } : { problem: t('kv:node.incomplete') }
    }

    case NODE_TYPE.fileData: {
      const summary = fileDataSummary(config)

      return summary && !fileDataProblem(config) ? { code: summary } : { problem: t('fileData:incomplete') }
    }

    case NODE_TYPE.knowledge: {
      const summary = knowledgeSummary(config)

      return summary && !knowledgeProblem(config) ? { code: summary } : { problem: t('knowledge:node.incomplete') }
    }

    default: {
      // An inline task names its job type; the job behind it is the workflow's own.
      const inline = inlineTaskOf(step)
      const call = inline && connectorCallOf(step)

      // An app step names its action, as the app calls it; the HTTP job under it is not the user's concern.
      if (call) {
        const action = knownAppTypes().flatMap(type => type.app?.actions ?? []).find(a => a.name === call.action)

        return call.action ? { text: action?.title || actionLabel(call.action), strong: true } : { problem: t('apps.pickAction') }
      }

      // A database step names the worker's connection and what the query does.
      if (inline?.jobType === SQL_JOB_TYPE) {
        const sql = sqlStepOf(step)

        return sql.connection ? { code: `${sql.connection} · ${sql.verb}` } : { problem: t('inlineTasks:sql.noConnection') }
      }

      if (inline) return inline.jobType ? { text: `${inline.jobType} · ${inline.workerId}`, strong: true } : { problem: t('inlineTasks:flowNode.noJobType') }

      return jobName ? { text: jobName, strong: true } : { problem: t('flowNode.noJob') }
    }
  }
}

/** The rows of an If / else: if, else if ... with their expressions, then else (the default port). */
function switchBranches(step) {
  const branches = { default: { kind: 'else' } }

  switchCases(step).forEach((item, index) => {
    if (typeof item?.port !== 'string' || !item.port) return

    const text = typeof item.expression === 'string' ? item.expression.trim() : ''
    // The card is narrow: one whole {{ ... }} is shown without its braces.
    const code = /^\{\{[^{}]*\}\}$/.test(text) ? text.slice(2, -2).trim() : text

    branches[item.port] = { kind: index === 0 ? 'if' : 'elseIf', code }
  })

  return branches
}

/** A node of the graph, in the builder and in the read-only views. */
function FlowNode({ id, data, selected }) {
  const { t } = useTranslation('builder')
  const { step, jobsMap, readOnly, run, inRun, dimmed, branches, incomingCount = 0, ports, connectedPorts, onAddNext, onAction, innerCount, pinned } = data

  // React Flow measures the handles when the card changes size. A renamed port does not change
  // it, and edges to a handle that was not measured are not drawn.
  const updateNodeInternals = useUpdateNodeInternals()
  const handles = `${step.nodeType}:${ports.map(p => p.id).join()}:${connectedPorts?.join()}`

  const measuredHandles = useRef(handles)

  // Not on mount: React Flow measures a new card itself, and would fit the view to the first
  // one it is told about.
  useEffect(() => {
    if (measuredHandles.current === handles) return

    measuredHandles.current = handles
    updateNodeInternals(id)
  }, [id, handles, updateNodeInternals])

  const type = nodeTypeOf(step.nodeType)
  const isTask = step.nodeType === NODE_TYPE.task
  // Waiting for an event or an answer: running for the engine, but nothing runs.
  const waiting = isWaitingNode(run, step.nodeType) || run?.agent?.awaitingApproval?.length > 0

  // Builder tüm işleri zaten yüklediği için haritadan okuyor. Detay ve run ekranları
  // yalnızca ilgili adımların işlerini biliyor, orada isim adımın üzerinden geliyor.
  const subWorkflow = useWorkflow(runsWorkflow(step) ? step.config?.workflowId || null : null)
  const body = bodyOf(t, step, jobsMap?.[step.jobId]?.displayName ?? step.jobDisplayName, incomingCount, subWorkflow?.name, innerCount)

  const classNames = [
    'wfb-node',
    `wfb-${type.className}-node`,
    selected && 'wfb-node--selected',
    (body.problem || body.invalid) && !readOnly && 'wfb-node--invalid',
    readOnly && 'wfb-node--readonly',
    dimmed && 'wfb-node--dimmed',
    step.disabled && canBeDisabled(step) && 'wfb-node--disabled',
    run && (waiting ? 'wfb-node--waiting' : `wfb-node--status-${run.status}`),
    data.aiChange && `wfb-node--ai-${data.aiChange}`,
  ].filter(Boolean).join(' ')

  return (
    <div className={classNames} data-tour="canvas.step">
      {/* Shown while the pointer is over the card, as in n8n: the common actions, and the whole menu behind "more". */}
      {!readOnly && onAction && (
        <div className="wfb-node-toolbar nodrag nopan" onClick={e => e.stopPropagation()} onDoubleClick={e => e.stopPropagation()}>
          {[
            ['edit', 'edit', t('contextMenu.edit')],
            ['test', 'play_arrow', t('test.step')],
            ['addNext', 'add', t('contextMenu.addNext')],
            ['duplicate', 'content_copy', t('contextMenu.duplicate')],
            ...(canBeDisabled(step) ? [['toggleDisabled', step.disabled ? 'play_circle' : 'pause_circle', t(step.disabled ? 'contextMenu.enable' : 'contextMenu.disable')]] : []),
            ['delete', 'delete_outline', t('contextMenu.delete')],
            ['more', 'more_horiz', t('contextMenu.more')],
          ].map(([action, icon, label]) => (
            <button
              key={action}
              type="button"
              data-tour={action === 'more' ? 'canvas.step-menu' : undefined}
              className={`wfb-node-toolbar-btn${action === 'delete' ? ' wfb-node-toolbar-btn--danger' : ''}`}
              title={label}
              aria-label={label}
              onClick={e => onAction(action, step.tempId, e)}
            >
              <Icon name={icon} size={16} />
            </button>
          ))}
        </div>
      )}

      {step.nodeType === NODE_TYPE.merge ? (
        // İki giriş de solda. Aynı noktaya birden fazla kenar bağlanabiliyor, ama iki ayrı
        // nokta birleşmenin ne olduğunu grafikte doğrudan gösteriyor.
        <>
          <Handle type="target" position={Position.Left} id="input-1" style={{ top: '28%' }} isConnectable={!readOnly} />
          <Handle type="target" position={Position.Left} id="input-2" style={{ top: '72%' }} isConnectable={!readOnly} />
        </>
      ) : (
        <Handle type="target" position={Position.Left} isConnectable={!readOnly} />
      )}

      {/* The kind of node is the left of the card: a tile in its colour. */}
      {/* A step that talks to a known service shows the service's logo, as n8n does. */}
      {hasServiceLogo(step.service || step.config?.app) ? (
        <div className="wfb-node-icon wfb-node-icon--service" title={type.label} aria-hidden="true">
          <ServiceLogo service={step.service || step.config?.app} size={20} />
        </div>
      ) : (
        <div className="wfb-node-icon" title={type.label} aria-hidden="true">
          <Icon name={type.icon} size={22} />
        </div>
      )}

      <div className="wfb-node-main">
        <div className="wfb-node-header">
          <span className="wfb-node-title" title={step.key ? `${step.stepName} (${step.key})` : step.stepName}>
            {step.stepName || <em>{t('step.unnamed')}</em>}
          </span>

          {pinned && (
            <span className="wfb-node-pin" title={t('pin.badgeHint')}>
              <Icon name="push_pin" size={11} /> {t('pin.badge')}
            </span>
          )}

          {step.disabled && canBeDisabled(step) && (
            <span className="wfb-node-off" title={t('flowNode.disabledHint')}>
              <Icon name="pause_circle" size={11} /> {t('flowNode.disabled')}
            </span>
          )}

          {/* The API reports no outcome for nodes without a job; a run must not call them idle. */}
          {/* On the canvas being edited, only steps the shown run reached get a badge. */}
          {inRun && (run || (readOnly && isTask)) && <RunStatusBadge run={run} waiting={waiting} label={step.nodeType === NODE_TYPE.approval ? t('run.awaitingApproval') : step.nodeType === NODE_TYPE.agent ? t('run.awaitingDecision') : null} />}
        </div>

        <div className="wfb-node-body">
          {body.problem && <span className="wfb-node-placeholder wfb-node-placeholder--danger">{body.problem}</span>}
          {body.code && <code className="wfb-condition-expr" title={body.code}>{body.code}</code>}
          {body.text && <span className={body.strong ? 'wfb-node-job' : 'wfb-node-placeholder'} title={body.text}>{body.text}</span>}
        </div>

        <BranchLabels branches={branches} />

        {run
          ? <RunMetaRow run={run} />
          : isTask && (step.delaySeconds > 0 || step.policy) && (
            <div className="wfb-node-meta">
              {step.delaySeconds > 0 && (
                <span className="wfb-node-tag">
                  <Icon name="schedule" size={11} /> {t('flowNode.delay', { seconds: step.delaySeconds })}
                </span>
              )}
              {step.policy && (
                <span className="wfb-node-tag" title={t('policy.toggle')}>
                  <Icon name="replay" size={11} /> {t('flowNode.attempts', { count: step.policy.maxAttempts })}
                </span>
              )}
            </div>
          )}

        <NodePorts
          stepId={step.tempId}
          ports={ports}
          branching={isBranching(step)}
          readOnly={readOnly}
          connected={connectedPorts}
          onAddNext={onAddNext}
          branches={step.nodeType === NODE_TYPE.switch ? switchBranches(step) : undefined}
        />
      </div>
    </div>
  )
}

const MemoFlowNode = memo(FlowNode)

/**
 * A ForEach or TryCatch that holds steps: its card in the top left corner of a box, and the steps inside it drawn as
 * nodes of the box. Dragging the box moves them with it; a step is dragged in or out of it.
 */
function BoxNode(props) {
  const { t } = useTranslation('builder')
  const { data } = props
  const tryCatch = data.step.nodeType === NODE_TYPE.tryCatch

  return (
    <div
      className={`wfb-box wfb-box--${tryCatch ? 'try' : 'each'}${props.selected ? ' wfb-box--selected' : ''}${data.dropTarget ? ' wfb-box--drop' : ''}${data.aiChange ? ` wfb-box--ai-${data.aiChange}` : ''}`}
      style={{ width: data.box.width, height: data.box.height }}
    >
      <MemoFlowNode {...props} />
      <span className="wfb-box-caption">
        <Icon name={tryCatch ? 'shield' : 'repeat'} size={13} />
        {tryCatch ? t('box.tryCaption') : t('box.eachCaption')}
      </span>
      {data.innerCount === 0 && <span className="wfb-box-empty">{t('box.empty')}</span>}
    </div>
  )
}

export const BoxFlowNode = memo(BoxNode)

export default MemoFlowNode
