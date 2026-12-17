import { describe, expect, it } from 'vitest'
import { noteBox, noteNodes, notesFromApi, notesToApi, withNote } from './notes'

const stored = [{ text: 'a', x: 5, y: 6, width: 300, height: 200, other: true }, 'text', null, { text: 'b' }]

describe('notes', () => {
  it('come back as they were stored', () => {
    expect(notesToApi(notesFromApi(stored))).toEqual(stored)
    expect(notesToApi(notesFromApi(null))).toBeNull()
  })

  it('are drawn where they are, and only when they are notes', () => {
    const notes = notesFromApi(stored)

    expect(noteNodes(notes).map(n => n.data.text)).toEqual(['a', 'b'])
    expect(noteBox(stored[0])).toEqual({ text: 'a', x: 5, y: 6, width: 300, height: 200 })
    expect(Number.isFinite(noteBox(stored[3], 3).x)).toBe(true)
  })

  it('keep what an edit does not touch', () => {
    const doc = { notes: notesFromApi(stored) }
    const next = withNote(doc, doc.notes[0].id, { text: 'c' })

    expect(notesToApi(next.notes)).toEqual([{ ...stored[0], text: 'c' }, ...stored.slice(1)])
    expect(withNote(doc, doc.notes[0].id, { x: 5 })).toBe(doc)
    expect(withNote(doc, 'other', { x: 5 })).toBe(doc)
  })
})
