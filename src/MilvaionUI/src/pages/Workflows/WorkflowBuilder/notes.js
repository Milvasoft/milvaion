/**
 * Notes on the canvas. The API stores a list of whatever JSON the editor puts there and nothing
 * reads it, so what this editor does not know is kept as it is.
 *
 * In the document a note is `{ id, value }`: `value` is what is stored, and `id` is only used
 * while editing.
 */

export const NOTE_WIDTH = 220
export const NOTE_HEIGHT = 120
export const NOTE_MIN_WIDTH = 120
export const NOTE_MIN_HEIGHT = 60

let _noteSeq = 1
export const newNoteId = () => `note-${_noteSeq++}`

const isObject = (value) => value !== null && typeof value === 'object' && !Array.isArray(value)

export const notesFromApi = (notes) => Array.isArray(notes) ? notes.map(value => ({ id: newNoteId(), value })) : []

export const notesToApi = (notes) => notes.length > 0 ? notes.map(n => n.value) : null

const number = (value, fallback) => Number.isFinite(value) ? value : fallback

/** Where and how a note is drawn, or null for something that is not a note. */
export function noteBox(value, index = 0) {
  if (!isObject(value) || typeof value.text !== 'string') return null

  return {
    text: value.text,
    // Above the steps, for a note that was not placed here.
    x: number(value.x, 40 + index * (NOTE_WIDTH + 20)),
    y: number(value.y, -NOTE_HEIGHT - 40),
    width: Math.max(NOTE_MIN_WIDTH, number(value.width, NOTE_WIDTH)),
    height: Math.max(NOTE_MIN_HEIGHT, number(value.height, NOTE_HEIGHT)),
  }
}

/** The document with some fields of a note changed. */
export function withNote(doc, id, changes) {
  const note = doc.notes.find(n => n.id === id)

  if (!note || Object.keys(changes).every(key => note.value[key] === changes[key])) return doc

  return { ...doc, notes: doc.notes.map(n => n.id === id ? { ...n, value: { ...n.value, ...changes } } : n) }
}

// React Flow raises a selected node by 1000; a selected note stays behind the steps too.
const BEHIND = -2000

export const miniMapColor = (node) => node.type === 'note' ? 'color-mix(in srgb, #eab308 35%, transparent)' : 'var(--accent-color)'

/** React Flow nodes of the notes, behind everything else. */
export const noteNodes = (notes, more) => notes.flatMap(({ id, value }, index) => {
  const box = noteBox(value, index)

  return box === null ? [] : [{
    id,
    type: 'note',
    position: { x: box.x, y: box.y },
    width: box.width,
    height: box.height,
    zIndex: BEHIND,
    connectable: false,
    ...more?.(id),
    data: { text: box.text, ...more?.(id)?.data },
  }]
})
