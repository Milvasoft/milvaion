export const NODE_WIDTH = 240
export const NODE_HEIGHT = 90
export const H_GAP = 90
export const V_GAP = 40

/**
 * Kaydedilmiş pozisyonu olmayan adımlar için soldan sağa akan bir yerleşim üretir.
 *
 * Builder pozisyonları kaydediyor, ama bir workflow API üzerinden ya da MCP ile oluşturulduysa
 * pozisyon hiç yazılmamış olabilir. O durumda hepsi (0,0) noktasında üst üste binerdi.
 *
 * Kartın yüksekliği portlarına göre değişiyor; `height` verilmişse o kullanılıyor. Bir kutu (içinde adımlar tutan
 * ForEach ya da TryCatch) daha geniş: `width` verilmişse sütun o kadar yer kaplıyor.
 */
export function autoLayout(steps, edges) {
  const stepIds = new Set(steps.map(s => s.id))
  const incoming = new Map(steps.map(s => [s.id, []]))
  const outgoing = new Map(steps.map(s => [s.id, []]))

  for (const edge of edges || []) {
    if (!stepIds.has(edge.sourceStepId) || !stepIds.has(edge.targetStepId)) continue
    incoming.get(edge.targetStepId).push(edge.sourceStepId)
    outgoing.get(edge.sourceStepId).push(edge.targetStepId)
  }

  // Kahn'ın algoritması: her düğümün seviyesi, kendisine gelen en uzun yolun uzunluğu.
  const levels = new Map()
  const inDegree = new Map()
  const queue = []

  for (const step of steps) {
    const degree = incoming.get(step.id).length
    inDegree.set(step.id, degree)

    if (degree === 0) {
      queue.push(step.id)
      levels.set(step.id, 0)
    }
  }

  for (let i = 0; i < queue.length; i++) {
    const current = queue[i]
    const level = levels.get(current) ?? 0

    for (const child of outgoing.get(current) || []) {
      levels.set(child, Math.max(levels.get(child) ?? 0, level + 1))

      const remaining = inDegree.get(child) - 1
      inDegree.set(child, remaining)

      if (remaining === 0) queue.push(child)
    }
  }

  // Döngü varsa bazı düğümler kuyruğa hiç girmez. Grafiği çizmeyi büsbütün bırakmaktansa
  // onları sıfırıncı seviyeye koyuyoruz - bozuk bir DAG'ı görebilmek onu düzeltmenin ön koşulu.
  const grouped = new Map()

  for (const step of steps) {
    const level = levels.get(step.id) ?? 0
    if (!grouped.has(level)) grouped.set(level, [])
    grouped.get(level).push(step)
  }

  const positions = new Map()

  // Her sütun, içindeki en geniş kart kadar yer kaplıyor.
  const columnX = new Map()
  let x = 40

  for (const level of [...grouped.keys()].sort((a, b) => a - b)) {
    columnX.set(level, x)
    x += Math.max(...grouped.get(level).map(step => step.width ?? NODE_WIDTH)) + H_GAP
  }

  for (const [level, group] of grouped) {
    group.sort((a, b) => (a.order ?? 0) - (b.order ?? 0))

    let y = 40

    for (const step of group) {
      positions.set(step.id, { x: columnX.get(level), y })
      y += (step.height ?? NODE_HEIGHT) + V_GAP
    }
  }

  return positions
}
