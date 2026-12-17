/*
 * A small fuzzy filter for short labels (page names, actions). Matching ignores case and accents,
 * so "is akisi" finds "İş akışı" and "parametres" finds "Paramètres".
 */

/** Lower case without accents; the Turkish dotless and dotted i both become "i". */
export function normalizeText(value) {
  return String(value ?? '')
    .normalize('NFD')
    .replace(/[̀-ͯ]/g, '')
    .toLowerCase()
    .replace(/ı/g, 'i')
}

const isWordStart = (text, index) => index === 0 || /[\s\-_/.:>·(]/.test(text[index - 1])

/** True when every character of `query` appears in `text` in order. */
function isSubsequence(query, text) {
  let at = 0
  for (const char of text) {
    if (char === query[at]) at++
    if (at === query.length) return true
  }
  return query.length === 0
}

/**
 * How well `query` matches `text`: null for no match, otherwise a score (higher is better).
 * Every word of the query must be found in the text; a word at the start of the text or of a word in
 * it counts more. Without that, the letters of the query in order still match, with a low score.
 */
export function fuzzyScore(query, text) {
  const q = normalizeText(query).trim()
  const target = normalizeText(text)

  if (!q) return 0
  if (!target) return null

  const words = q.split(/\s+/).filter(Boolean)
  let score = 0
  let all = true

  for (const word of words) {
    const index = target.indexOf(word)
    if (index < 0) { all = false; break }

    if (index === 0) score += 100
    else if (isWordStart(target, index)) score += 60
    else score += 30
  }

  if (all) {
    if (target === q) score += 50
    // Shorter labels that match are closer to what was typed.
    return score - Math.min(target.length, 40) / 10
  }

  const compact = q.replace(/\s+/g, '')
  if (compact.length > 1 && isSubsequence(compact, target)) return 10 - Math.min(target.length, 40) / 10

  return null
}

/**
 * The items that match, best first; items with the same score keep their order. An empty query keeps all.
 * @param {Array} items
 * @param {string} query
 * @param {(item: any) => string | string[]} textOf the text (or texts, the best of which counts; the first is preferred) to match
 */
export function fuzzyFilter(items, query, textOf) {
  if (!normalizeText(query).trim()) return [...items]

  return items
    .map((item, index) => {
      const texts = [].concat(textOf(item)).filter(Boolean)
      // The first text is the label: a match there beats the same match in the others.
      const scores = texts.map((text, i) => {
        const score = fuzzyScore(query, text)
        return score === null ? null : score - (i > 0 ? 5 : 0)
      }).filter(s => s !== null)
      return { item, index, score: scores.length ? Math.max(...scores) : null }
    })
    .filter(entry => entry.score !== null)
    .sort((a, b) => b.score - a.score || a.index - b.index)
    .map(entry => entry.item)
}
