import { useEffect, useRef } from 'react'
import { useNodesInitialized, useReactFlow, useUpdateNodeInternals } from '@xyflow/react'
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
