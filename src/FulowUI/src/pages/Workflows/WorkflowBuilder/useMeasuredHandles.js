import { useEffect, useRef } from 'react'
import { useNodesInitialized, useReactFlow, useStore, useUpdateNodeInternals } from '@xyflow/react'
import { nodesWithoutHandles } from './flowNodes'

/**
 * React Flow draws an edge only between handles it has measured. A node object replaced before
 * its first measurement was taken over loses the measurement, and nothing measures it again,
 * because the card does not change size: then every edge of that node stays missing. After the
 * nodes are laid out, the ones without measured handles are measured once more.
 *
 * The handles can also be measured without the edges hearing of it: then every node has its
 * handle bounds and still no edge is drawn, until something else (a pan, a click) changes the
 * store. So the first time the nodes are laid out, all of them are measured once more, which
 * updates the store and draws the edges.
 *
 * @param {object[]} nodes The nodes on the canvas.
 */
export default function useMeasuredHandles(nodes) {
  const initialized = useNodesInitialized()
  const { getInternalNode } = useReactFlow()
  const updateNodeInternals = useUpdateNodeInternals()
  const remeasured = useRef(false)

  const edgeCount = useStore(s => s.edges.length)
  const domNode = useStore(s => s.domNode)

  // Sometimes the cards are never measured (they stay invisible, React Flow's `visibility: hidden` for unmeasured nodes)
  // or measured without their handles, and no edge is drawn until something else changes the store: a refresh, a pan.
  // Seen after a cold first visit and after moving between pages. While any node lacks its handles, or fewer edges are
  // on screen than React Flow knows, every node is measured again; also whenever the canvas changes size or comes
  // into view (a tab that was hidden). It stops as soon as everything is drawn.
  useEffect(() => {
    if (nodes.length === 0) return

    const ids = nodes.map(n => n.id)
    const started = Date.now()
    let timer

    const broken = () => {
      const handlesMissing = nodesWithoutHandles(nodes, id => getInternalNode(id)?.internals?.handleBounds).length > 0
      const drawn = domNode?.querySelectorAll('.react-flow__edge').length ?? 0

      return handlesMissing || drawn < edgeCount
    }

    const check = () => {
      if (!broken()) return

      updateNodeInternals(ids)

      if (Date.now() - started < 30000) timer = setTimeout(check, 300)
    }

    timer = setTimeout(check, 60)
    document.fonts?.ready?.then(() => { if (broken()) updateNodeInternals(ids) }).catch(() => {})

    const observer = domNode && typeof ResizeObserver !== 'undefined'
      ? new ResizeObserver(() => { if (broken()) updateNodeInternals(ids) })
      : null

    observer?.observe(domNode)

    return () => {
      clearTimeout(timer)
      observer?.disconnect()
    }
  }, [nodes, edgeCount, domNode, getInternalNode, updateNodeInternals])

  useEffect(() => {
    if (!initialized) return

    const frame = requestAnimationFrame(() => {
      if (!remeasured.current && nodes.length > 0) {
        remeasured.current = true
        updateNodeInternals(nodes.map(n => n.id))
        return
      }

      const missing = nodesWithoutHandles(nodes, id => getInternalNode(id)?.internals?.handleBounds)

      if (missing.length > 0) updateNodeInternals(missing)
    })

    return () => cancelAnimationFrame(frame)
  }, [initialized, nodes, getInternalNode, updateNodeInternals])
}
