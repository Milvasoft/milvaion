/**
 * React Flow keeps what it measured about a node on the node object itself. Nodes rebuilt from
 * the workflow definition do not have it, and without it React Flow drops the node's handles and
 * measures again, so its edges disappear for a moment. This carries the measurement over.
 *
 * @param {object[]} next Nodes just built from the definition.
 * @param {object[]} previous Nodes currently on the canvas.
 * @param {string[]} keys Further per-node UI state to keep, such as `selected`.
 */
export function keepNodeState(next, previous, keys = []) {
  const byId = new Map(previous.map(node => [node.id, node]))

  return next.map(node => {
    const known = byId.get(node.id)

    if (!known || known.type !== node.type) return node

    const kept = known.measured ? { measured: known.measured } : {}

    for (const key of keys)
      if (known[key] !== undefined) kept[key] = known[key]

    return { ...node, ...kept }
  })
}
