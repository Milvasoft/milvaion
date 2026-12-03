import { useEffect } from 'react'
import { useNodesInitialized, useReactFlow, useUpdateNodeInternals } from '@xyflow/react'
import { nodesWithoutHandles } from './flowNodes'

/**
 * React Flow draws an edge only between handles it has measured. A node object replaced before
 * its first measurement was taken over loses the measurement, and nothing measures it again,
 * because the card does not change size: then every edge of that node stays missing. After the
 * nodes are laid out, the ones without measured handles are measured once more.
 *
 * @param {object[]} nodes The nodes on the canvas.
 */
export default function useMeasuredHandles(nodes) {
  const initialized = useNodesInitialized()
  const { getInternalNode } = useReactFlow()
  const updateNodeInternals = useUpdateNodeInternals()

  useEffect(() => {
    if (!initialized) return

    const frame = requestAnimationFrame(() => {
      const missing = nodesWithoutHandles(nodes, id => getInternalNode(id)?.internals?.handleBounds)

      if (missing.length > 0) updateNodeInternals(missing)
    })

    return () => cancelAnimationFrame(frame)
  }, [initialized, nodes, getInternalNode, updateNodeInternals])
}
