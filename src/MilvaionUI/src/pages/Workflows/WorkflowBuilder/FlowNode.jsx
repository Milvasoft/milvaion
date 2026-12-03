import { memo, useEffect, useRef } from 'react'
import { Handle, Position, useUpdateNodeInternals } from '@xyflow/react'
import Icon from '../../../components/Icon'
import NodePorts from './NodePorts'
import { nodeTypeOf } from './nodeCatalog'
import { isSingleExpression } from './expressions'
import { NODE_TYPE, isBranching, runsWorkflow, switchCases } from './workflowDoc'
import { RunStatusBadge, RunMetaRow, BranchLabels } from './NodeRunParts'
import { isWaitingNode } from '../approvals'
import { useWorkflow } from '../workflowLookup'
import { subWorkflowLabel } from '../subWorkflows'

/** The second line of the card: what the node does. */
function bodyOf(step, jobName, incomingCount, subWorkflowName) {
  const config = step.config ?? {}
  const branches = (count) => `${count} branch${count === 1 ? '' : 'es'}`

  switch (step.nodeType) {
    case NODE_TYPE.condition: {
      const expression = typeof config.expression === 'string' ? config.expression.trim() : ''

      return expression ? { code: expression, invalid: !isSingleExpression(expression) } : { problem: 'No expression' }
    }

    case NODE_TYPE.switch: {
      const count = switchCases(step).length

      return count > 0 ? { text: `${count} case${count === 1 ? '' : 's'}` } : { problem: 'No cases' }
    }

    case NODE_TYPE.merge:
      if (config.mode === 'any') return { text: 'Waits for any branch' }
      if (config.mode === 'count') return { text: `Waits for ${config.count ?? '?'} of ${branches(incomingCount)}` }

      return { text: incomingCount > 0 ? `Waits for ${branches(incomingCount)}` : 'Waits for all branches' }

    case NODE_TYPE.delay:
      if (config.until != null) return { text: `Until ${config.until}` }

      return { text: typeof config.seconds === 'string' ? `Waits ${config.seconds} seconds` : `Waits ${config.seconds ?? 0}s` }

    case NODE_TYPE.waitForEvent: {
      const name = typeof config.eventName === 'string' ? config.eventName.trim() : ''

      return name ? { code: config.correlation ? `${name} · ${config.correlation}` : name } : { problem: 'No event' }
    }

    case NODE_TYPE.subWorkflow:
      return config.workflowId ? { text: subWorkflowLabel(config, subWorkflowName), strong: true } : { problem: 'No workflow selected' }

    case NODE_TYPE.agent: {
      if (!config.connection) return { problem: 'No AI connection' }

      const tools = Array.isArray(config.tools) ? config.tools.length : 0

      return { text: `${config.connection}${config.model ? ` · ${config.model}` : ''} · ${tools} tool${tools === 1 ? '' : 's'}`, strong: true }
    }

    case NODE_TYPE.forEach: {
      if (!config.workflowId) return { problem: 'No workflow selected' }
      if (typeof config.items !== 'string' || !config.items.trim()) return { problem: 'No list' }

      return { text: `${subWorkflowLabel(config, subWorkflowName)} · ${config.concurrency ?? 5} at a time`, strong: true }
    }

    case NODE_TYPE.approval: {
      const title = typeof config.title === 'string' ? config.title.trim() : ''
      const roles = Array.isArray(config.approverRoles) ? config.approverRoles : []
      const who = roles.length > 0 ? roles.join(', ') : config.allowLinkDecision ? 'anyone with a link' : null

      return title ? { text: who ? `${title} · ${who}` : title } : { problem: 'No title' }
    }

    default:
      return jobName ? { text: jobName, strong: true } : { problem: 'No job selected' }
  }
}

/** A node of the graph, in the builder and in the read-only views. */
function FlowNode({ id, data, selected }) {
  const { step, jobsMap, onDelete, readOnly, run, inRun, dimmed, branches, incomingCount = 0, ports, connectedPorts, onAddNext } = data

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
  const body = bodyOf(step, jobsMap?.[step.jobId]?.displayName ?? step.jobDisplayName, incomingCount, subWorkflow?.name)

  const classNames = [
    'wfb-node',
    `wfb-${type.className}-node`,
    selected && 'wfb-node--selected',
    (body.problem || body.invalid) && !readOnly && 'wfb-node--invalid',
    readOnly && 'wfb-node--readonly',
    dimmed && 'wfb-node--dimmed',
    run && (waiting ? 'wfb-node--waiting' : `wfb-node--status-${run.status}`),
  ].filter(Boolean).join(' ')

  return (
    <div className={classNames}>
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
      <div className="wfb-node-icon" title={type.label} aria-hidden="true">
        <Icon name={type.icon} size={22} />
      </div>

      <div className="wfb-node-main">
        <div className="wfb-node-header">
          <span className="wfb-node-title" title={step.key ? `${step.stepName} (${step.key})` : step.stepName}>
            {step.stepName || <em>Unnamed step</em>}
          </span>

          {/* The API reports no outcome for nodes without a job; a run must not call them idle. */}
          {readOnly
            ? inRun && (run || isTask) && <RunStatusBadge run={run} waiting={waiting} label={step.nodeType === NODE_TYPE.approval ? 'Awaiting approval' : step.nodeType === NODE_TYPE.agent ? 'Awaiting decision' : 'Waiting'} />
            : (
              <button
                className="wfb-node-delete nodrag"
                onClick={e => { e.stopPropagation(); onDelete(step.tempId) }}
                title="Delete step"
              >
                <Icon name="close" size={13} />
              </button>
            )}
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
                  <Icon name="schedule" size={11} /> {step.delaySeconds}s delay
                </span>
              )}
              {step.policy && (
                <span className="wfb-node-tag" title="Retry policy of this step">
                  <Icon name="replay" size={11} /> {step.policy.maxAttempts} attempt{step.policy.maxAttempts === 1 ? '' : 's'}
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
        />
      </div>
    </div>
  )
}

export default memo(FlowNode)
