import { useMemo, useCallback, useEffect, useRef, useState } from 'react'
import {
  ReactFlow,
  Background,
  Controls,
  MiniMap,
  MarkerType,
  Panel,
  ReactFlowProvider,
  applyNodeChanges,
} from '@xyflow/react'
import '@xyflow/react/dist/style.css'
import Icon from '../../components/Icon'
import StepNode from './WorkflowBuilder/StepNode'
import ConditionNode from './WorkflowBuilder/ConditionNode'
import MergeNode from './WorkflowBuilder/MergeNode'
import { autoLayout, NODE_WIDTH, H_GAP } from './WorkflowBuilder/autoLayout'
import { keepNodeState } from './WorkflowBuilder/flowNodes'
import './WorkflowBuilder/WorkflowBuilder.css'
import './WorkflowCanvas.css'

const nodeTypes = { stepNode: StepNode, conditionNode: ConditionNode, mergeNode: MergeNode }

// Aynı palet WorkflowDAG'dan geliyor; sunucudaki WorkflowStepStatus sırasına karşılık gelir.
const statusColors = {
  0: '#94a3b8',  // Pending
  1: '#3b82f6',  // Running
  2: '#22c55e',  // Completed
  3: '#ef4444',  // Failed
  4: '#a855f7',  // Skipped
  5: '#6b7280',  // Cancelled
  6: '#f59e0b',  // Delayed
}

/** Items in a step result: the elements of a JSON array, otherwise one. Null without a result. */
function countItems(output) {
  if (output == null || output === '') return null

  try {
    const value = JSON.parse(output)

    return Array.isArray(value) ? value.length : 1
  } catch {
    return 1
  }
}

/**
 * Salt okunur DAG görünümü. Builder ile aynı React Flow kurulumunu ve aynı node bileşenlerini
 * kullanır, böylece workflow üç ekranda da aynı görünür.
 */
 
function WorkflowCanvasInner({
  steps = [],
  edges = [],
  stepRuns = null,
  onStepClick = null,
  selectedStepId = null,
  height = 460,
}) {
  // Adım id'si → o adımın çalışma sonucu. Run ekranında dolu, tanım ekranlarında null.
  const runsByStepId = useMemo(() => {
    if (!stepRuns) return null

    return new Map(stepRuns.filter(r => r.workflowStepId).map(r => [r.workflowStepId, r]))
  }, [stepRuns])

  // Patlayan bir adımın aşağısında kalan her şey soluklaşsın: çalışmamış olmakla
  // atlanmış olmak farklı şeyler ve fark ekranda görünmeli.
  const blockedStepIds = useMemo(() => {
    if (!runsByStepId) return new Set()

    const failed = steps.filter(s => runsByStepId.get(s.id)?.status === 3).map(s => s.id)

    if (failed.length === 0) return new Set()

    const downstream = new Map()

    for (const edge of edges || []) {
      if (!downstream.has(edge.sourceStepId)) downstream.set(edge.sourceStepId, [])
      downstream.get(edge.sourceStepId).push(edge.targetStepId)
    }

    const blocked = new Set()
    const stack = [...failed]

    while (stack.length > 0) {
      const current = stack.pop()

      for (const next of downstream.get(current) || []) {
        // Çalışmış bir adım bloke değildir - dallanma sayesinde yolu bulmuş olabilir.
        if (blocked.has(next) || runsByStepId.get(next)) continue

        blocked.add(next)
        stack.push(next)
      }
    }

    return blocked
  }, [steps, edges, runsByStepId])

  // Bir adımdan çıkan kenarların etiketleri, kartın içinde gösterilmek üzere.
  // Kenarın üzerinde dururken uzaklaştığında okunmuyor, kenarlar kesiştiğinde de
  // hangi etiketin hangi kenara ait olduğu belirsizleşiyordu.
  const branchesByStepId = useMemo(() => {
    const map = new Map()

    for (const edge of edges || []) {
      const label = edge.label || edge.sourcePort

      if (!label) continue

      const port = (edge.sourcePort || '').toLowerCase()
      const tone = port === 'true' ? 'success' : port === 'false' ? 'danger' : 'neutral'

      if (!map.has(edge.sourceStepId)) map.set(edge.sourceStepId, [])
      map.get(edge.sourceStepId).push({ label, tone })
    }

    return map
  }, [edges])

  // Merge node kartı kaç dal beklediğini yazıyor, o sayı buradan geliyor.
  const incomingCountByStepId = useMemo(() => {
    const counts = new Map()

    for (const edge of edges || [])
      counts.set(edge.targetStepId, (counts.get(edge.targetStepId) ?? 0) + 1)

    return counts
  }, [edges])

  const flowNodes = useMemo(() => {
    const needsLayout = steps.some(s => s.positionX == null || s.positionY == null)
    const computed = needsLayout ? autoLayout(steps, edges) : null

    return steps.map((step, index) => {
      let type = 'stepNode'
      if (step.nodeType === 1) type = 'conditionNode'
      else if (step.nodeType === 2) type = 'mergeNode'

      const fallback = computed?.get(step.id) ?? { x: index * (NODE_WIDTH + H_GAP) + 40, y: 40 }

      return {
        id: step.id?.toString(),
        type,
        position: {
          x: step.positionX ?? fallback.x,
          y: step.positionY ?? fallback.y,
        },
        selected: selectedStepId != null && selectedStepId === step.id,
        draggable: false,
        connectable: false,
        deletable: false,
        data: {
          step: { ...step, tempId: step.id?.toString() },
          jobsMap: null,
          readOnly: true,
          run: runsByStepId?.get(step.id) ?? null,
          dimmed: blockedStepIds.has(step.id),
          branches: branchesByStepId.get(step.id) ?? null,
          incomingCount: incomingCountByStepId.get(step.id) ?? 0,
        },
      }
    })
  }, [steps, edges, selectedStepId, runsByStepId, blockedStepIds, branchesByStepId, incomingCountByStepId])

  // The nodes live in state only so the sizes React Flow measures are kept when a live update
  // rebuilds them. Everything else about them, selection included, comes from the props.
  const [nodes, setNodes] = useState(flowNodes)

  useEffect(() => {
    setNodes(prev => keepNodeState(flowNodes, prev))
  }, [flowNodes])

  const onNodesChange = useCallback((changes) => {
    const sizes = changes.filter(change => change.type === 'dimensions')

    if (sizes.length > 0) setNodes(prev => applyNodeChanges(sizes, prev))
  }, [])

  // Results can be large and a live run hands them over again on every reload; each is counted once.
  const countsRef = useRef(new Map())

  const itemCounts = useMemo(() => {
    const counts = new Map()

    for (const [stepId, run] of runsByStepId ?? []) {
      // Only what a completed step passed on.
      if (run.status !== 2) continue

      let known = countsRef.current.get(stepId)

      if (!known || known.output !== run.outputData) {
        known = { output: run.outputData, count: countItems(run.outputData) }
        countsRef.current.set(stepId, known)
      }

      if (known.count !== null) counts.set(stepId, known.count)
    }

    return counts
  }, [runsByStepId])

  const flowEdges = useMemo(() => (edges || []).map(edge => {
    const sourceRun = runsByStepId?.get(edge.sourceStepId)

    // Kenarı kaynağının sonucuyla boyuyoruz. Hangi dalın gerçekten yürüdüğü,
    // düğümleri tek tek okumadan bu sayede görülüyor.
    const color = sourceRun ? (statusColors[sourceRun.status] ?? '#646cff') : '#646cff'
    const traversed = !!sourceRun && (sourceRun.status === 2 || sourceRun.status === 3)

    return {
      id: `${edge.sourceStepId}-${edge.targetStepId}-${edge.sourcePort ?? ''}`,
      source: edge.sourceStepId?.toString(),
      target: edge.targetStepId?.toString(),
      sourceHandle: edge.sourcePort || null,
      targetHandle: edge.targetPort || null,
      // Dal etiketi bilerek yok: kaynak düğümün içinde gösteriliyor. Kenarda yalnızca
      // kaynağın ürettiği öğe sayısı duruyor.
      ...(itemCounts.has(edge.sourceStepId) && {
        label: `${itemCounts.get(edge.sourceStepId)} ${itemCounts.get(edge.sourceStepId) === 1 ? 'item' : 'items'}`,
        labelStyle: { fill: 'var(--text-secondary)', fontSize: 10, fontWeight: 600 },
        labelBgStyle: { fill: 'var(--bg-secondary)' },
        labelBgPadding: [5, 2],
        labelBgBorderRadius: 4,
      }),
      animated: sourceRun?.status === 1,
      style: {
        stroke: color,
        strokeWidth: traversed ? 2.5 : 1.5,
        strokeDasharray: runsByStepId && !traversed ? '6 4' : undefined,
        opacity: runsByStepId && !sourceRun ? 0.35 : 1,
      },
      markerEnd: { type: MarkerType.ArrowClosed, color },
    }
  }), [edges, runsByStepId, itemCounts])

  const handleNodeClick = useCallback((_event, node) => {
    onStepClick?.(node.data.step, node.data.run)
  }, [onStepClick])

  return (
    <div className="wfc-canvas" style={{ height }}>
      <ReactFlow
        nodes={nodes}
        onNodesChange={onNodesChange}
        edges={flowEdges}
        nodeTypes={nodeTypes}
        onNodeClick={onStepClick ? handleNodeClick : undefined}
        proOptions={{ hideAttribution: true }}
        fitView
        fitViewOptions={{ padding: 0.2 }}
        nodesDraggable={false}
        nodesConnectable={false}
        elementsSelectable={!!onStepClick}
        deleteKeyCode={null}
        className="wfb-reactflow"
      >
        <Background variant="dots" gap={16} size={1} color="var(--border-color)" />
        <Controls showInteractive={false} />

        {steps.length > 6 && (
          <MiniMap
            nodeStrokeWidth={3}
            pannable
            zoomable
            nodeColor="var(--accent-color)"
            maskColor="rgba(0,0,0,0.35)"
            style={{ background: 'var(--bg-secondary)' }}
          />
        )}

        {steps.length === 0 && (
          <Panel position="top-center" className="wfb-empty-hint">
            <Icon name="schema" size={18} />
            This workflow has no steps yet
          </Panel>
        )}
      </ReactFlow>
    </div>
  )
}

export default function WorkflowCanvas(props) {
  return (
    <ReactFlowProvider>
      <WorkflowCanvasInner {...props} />
    </ReactFlowProvider>
  )
}
