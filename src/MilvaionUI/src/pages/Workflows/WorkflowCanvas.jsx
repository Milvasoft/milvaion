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
import { useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'
import FlowNode from './WorkflowBuilder/FlowNode'
import NoteNode from './WorkflowBuilder/NoteNode'
import { miniMapColor, noteNodes, notesFromApi } from './WorkflowBuilder/notes'
import { cardHeight, drawnPort, drawnPorts, drawnTarget } from './WorkflowBuilder/workflowDoc'
import { autoLayout, NODE_WIDTH, H_GAP } from './WorkflowBuilder/autoLayout'
import useMeasuredHandles from './WorkflowBuilder/useMeasuredHandles'
import { keepNodeState } from './WorkflowBuilder/flowNodes'
import './WorkflowBuilder/WorkflowBuilder.css'
import './WorkflowCanvas.css'

const nodeTypes = { flow: FlowNode, note: NoteNode }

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
  notes = null,
  stepRuns = null,
  onStepClick = null,
  selectedStepId = null,
  height = 460,
}) {
  const { t } = useTranslation('workflows')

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
  // hangi etiketin hangi kenara ait olduğu belirsizleşiyordu. Portları kart kendisi yazıyor.
  const branchesByStepId = useMemo(() => {
    const map = new Map()

    for (const edge of edges || []) {
      if (!edge.label) continue

      const tone = edge.sourcePort === 'true' ? 'success' : edge.sourcePort === 'false' || edge.sourcePort === 'error' ? 'danger' : 'neutral'

      if (!map.has(edge.sourceStepId)) map.set(edge.sourceStepId, [])
      map.get(edge.sourceStepId).push({ label: edge.label, tone })
    }

    return map
  }, [edges])

  const outputsByStepId = useMemo(() => {
    const map = new Map()

    for (const edge of edges || []) {
      if (!map.has(edge.sourceStepId)) map.set(edge.sourceStepId, [])
      map.get(edge.sourceStepId).push(edge.sourcePort)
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
    const computed = needsLayout ? autoLayout(steps.map(s => ({ ...s, height: cardHeight(s) })), edges) : null

    return steps.map((step, index) => {
      const fallback = computed?.get(step.id) ?? { x: index * (NODE_WIDTH + H_GAP) + 40, y: 40 }

      return {
        id: step.id?.toString(),
        type: 'flow',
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
          inRun: runsByStepId !== null,
          dimmed: blockedStepIds.has(step.id),
          branches: branchesByStepId.get(step.id) ?? null,
          incomingCount: incomingCountByStepId.get(step.id) ?? 0,
          ports: drawnPorts(step, outputsByStepId.get(step.id) ?? []),
          connectedPorts: (outputsByStepId.get(step.id) ?? []).map(port => drawnPort(step, port)),
        },
      }
    })
  }, [steps, edges, selectedStepId, runsByStepId, blockedStepIds, branchesByStepId, incomingCountByStepId, outputsByStepId])

  const noteList = useMemo(() => noteNodes(notesFromApi(notes), () => ({ draggable: false, selectable: false, focusable: false, deletable: false, data: { readOnly: true } })), [notes])

  const allNodes = useMemo(() => [...noteList, ...flowNodes], [noteList, flowNodes])

  // The nodes live in state only so the sizes React Flow measures are kept when a live update
  // rebuilds them. Everything else about them, selection included, comes from the props.
  const [nodes, setNodes] = useState(allNodes)

  useEffect(() => {
    // The first nodes are the state already: copying them would drop what React Flow measures meanwhile.
    setNodes(prev => prev === allNodes ? prev : keepNodeState(allNodes, prev))
  }, [allNodes])

  useMeasuredHandles(nodes)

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

  const stepsById = useMemo(() => new Map(steps.map(s => [s.id, s])), [steps])

  const flowEdges = useMemo(() => (edges || []).map((edge, index) => {
    const sourceRun = runsByStepId?.get(edge.sourceStepId)

    const targetRun = runsByStepId?.get(edge.targetStepId)
    const port = drawnPort(stepsById.get(edge.sourceStepId), edge.sourcePort)

    // Yürünen dal: kaynağı bitmiş ve hedefi atlanmamış. Başarısız bir görevden çıkan kenar ya
    // hata portundadır ya da başarısızlığa bakan, gerçekten çalışmış bir adıma gider.
    const targetStarted = targetRun != null && targetRun.status !== 0 && targetRun.status !== 4
    // A node without a job says which port it went out of; an older server reports no such node,
    // and then the way was taken when the step behind it started.
    const sourceIsTask = (stepsById.get(edge.sourceStepId)?.nodeType ?? 0) === 0
    const followed = targetRun?.status !== 4 && (
      !sourceIsTask
        ? sourceRun ? sourceRun.status === 2 && (port === 'any' || !sourceRun.port || sourceRun.port === port) : targetStarted
        : sourceRun?.status === 2 ? port !== 'error' : sourceRun?.status === 3 && (port === 'error' || targetStarted))

    // Kenarı kaynağının sonucuyla boyuyoruz. Hangi dalın gerçekten yürüdüğü,
    // düğümleri tek tek okumadan bu sayede görülüyor.
    const color = sourceRun ? (statusColors[sourceRun.status] ?? '#646cff') : '#646cff'
    const items = followed && sourceIsTask && sourceRun?.status === 2 ? itemCounts.get(edge.sourceStepId) : undefined

    return {
      id: `${edge.sourceStepId}-${edge.targetStepId}-${index}`,
      source: edge.sourceStepId?.toString(),
      target: edge.targetStepId?.toString(),
      sourceHandle: port,
      targetHandle: drawnTarget(stepsById.get(edge.targetStepId), edge.targetPort),
      // Dal etiketi bilerek yok: kaynak düğümün içinde gösteriliyor. Kenarda yalnızca
      // kaynağın ürettiği öğe sayısı duruyor.
      ...(items !== undefined && {
        label: t('canvas.items', { count: items }),
        labelStyle: { fill: 'var(--text-secondary)', fontSize: 10, fontWeight: 600 },
        labelBgStyle: { fill: 'var(--bg-secondary)' },
        labelBgPadding: [5, 2],
        labelBgBorderRadius: 4,
      }),
      animated: sourceRun?.status === 1,
      style: {
        stroke: color,
        strokeWidth: followed ? 2.5 : 1.5,
        strokeDasharray: runsByStepId && !followed ? '6 4' : undefined,
        opacity: runsByStepId && !sourceRun && !followed ? 0.35 : 1,
      },
      markerEnd: { type: MarkerType.ArrowClosed, color },
    }
  }), [edges, stepsById, runsByStepId, itemCounts, t])

  const handleNodeClick = useCallback((_event, node) => {
    if (node.type === 'flow') onStepClick?.(node.data.step, node.data.run)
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
            nodeColor={miniMapColor}
            maskColor="rgba(0,0,0,0.35)"
            style={{ background: 'var(--bg-secondary)' }}
          />
        )}

        {steps.length === 0 && (
          <Panel position="top-center" className="wfb-empty-hint">
            <Icon name="schema" size={18} />
            {t('canvas.noSteps')}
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
