/**
 * React Flow keeps what it measured about a node on the node object itself. Nodes rebuilt from
 * the workflow definition do not have it, and without it React Flow drops the node's handles and
 * measures again, so its edges disappear for a moment. This carries the measurement over.
 *
 * @param {object[]} next Nodes just built from the definition.
 * @param {object[]} previous Nodes currently on the canvas.
 */
export function keepNodeState(next, previous) {
  const byId = new Map(previous.map(node => [node.id, node]))

  return next.map(node => {
    const known = byId.get(node.id)

    if (!known || known.type !== node.type) return node

    const kept = known.measured ? { measured: known.measured } : {}

    // A node in the middle of a drag keeps the place the pointer has it in.
    if (known.dragging) Object.assign(kept, { dragging: true, position: known.position })

    return { ...node, ...kept }
  })
}

/**
 * Steps on the canvas whose handles React Flow has not measured, so that their edges cannot be
 * drawn. Every step has an output handle; notes have none and are left out.
 *
 * @param {object[]} nodes Nodes on the canvas.
 * @param {(id: string) => ({ source?: object[], target?: object[] }|null|undefined)} handleBoundsOf What React Flow measured.
 */
export function nodesWithoutHandles(nodes, handleBoundsOf) {
  return nodes
    .filter(node => (node.type === 'flow' || node.type === 'box') && !node.hidden && !(handleBoundsOf(node.id)?.source?.length > 0))
    .map(node => node.id)
}
