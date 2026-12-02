/**
 * Control and formatting characters can hide or reorder text, so they are shown as escapes. A Windows line break is only a
 * line break; a carriage return anywhere else is shown.
 */
export const visible = (text) => (text || '').replace(/\r\n/g, '\n').replace(/[\p{Cf}\p{Co}\p{Cn}\p{Zl}\p{Zp}]|(?![\n\t])\p{Cc}/gu, c => `\\u{${c.codePointAt(0).toString(16)}}`)

/** Lines of two texts side by side: kept, removed and added ones. */
export function diffLines(before, after) {
  const a = before ? before.split('\n') : []
  const b = after ? after.split('\n') : []

  // The table grows with both lengths; beyond this the texts are shown one after the other.
  if (a.length * b.length > 250000) return [...a.map(text => ({ kind: 'removed', text })), ...b.map(text => ({ kind: 'added', text }))]

  const length = Array.from({ length: a.length + 1 }, () => new Uint32Array(b.length + 1))
  for (let i = a.length - 1; i >= 0; i--) {
    for (let j = b.length - 1; j >= 0; j--) {
      length[i][j] = a[i] === b[j] ? length[i + 1][j + 1] + 1 : Math.max(length[i + 1][j], length[i][j + 1])
    }
  }

  const lines = []
  let i = 0
  let j = 0
  while (i < a.length || j < b.length) {
    if (i < a.length && j < b.length && a[i] === b[j]) { lines.push({ kind: 'kept', text: a[i] }); i++; j++ }
    else if (j >= b.length || (i < a.length && length[i + 1][j] >= length[i][j + 1])) { lines.push({ kind: 'removed', text: a[i] }); i++ }
    else { lines.push({ kind: 'added', text: b[j] }); j++ }
  }
  return lines
}
