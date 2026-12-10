import { describe, expect, it } from 'vitest'
import { acceptsFile, findFileRefs, formatBytes, isFileRef, normalizeFileHint, parseFileRef, resolveFileUrl } from './fileRefs'

const ID = '0193b6a1-7c2e-7d4f-9a1b-2c3d4e5f6a7b'

describe('parseFileRef', () => {
  it('reads the parts of a ref and decodes the name', () => {
    expect(parseFileRef(`milvaion://default/runs/${ID}/my%20report.csv`)).toEqual({
      project: 'default', scope: 'runs', id: ID, name: 'my report.csv',
    })
  })

  it('refuses incomplete or malformed refs', () => {
    expect(parseFileRef('milvaion://default/runs/report.csv')).toBeNull()
    expect(parseFileRef(`milvaion://default/runs/not-a-guid/a.csv`)).toBeNull()
    expect(parseFileRef(`milvaion://Bad_Slug/runs/${ID}/a.csv`)).toBeNull()
    expect(parseFileRef(`https://default/runs/${ID}/a.csv`)).toBeNull()
    expect(parseFileRef(`milvaion://default/runs/${ID}/%E0%A4%A`)).toBeNull()
    expect(parseFileRef(null)).toBeNull()
  })

  it('recognises the scheme case-insensitively', () => {
    expect(isFileRef('MILVAION://x')).toBe(true)
    expect(isFileRef('file://x')).toBe(false)
  })
})

describe('findFileRefs', () => {
  it('finds distinct refs in JSON text', () => {
    const json = JSON.stringify({ a: `milvaion://p/runs/${ID}/a.csv`, b: [`milvaion://p/runs/${ID}/a.csv`], c: 'plain' })
    const refs = findFileRefs(json)

    expect(refs).toHaveLength(1)
    expect(refs[0].name).toBe('a.csv')
  })

  it('returns nothing for text without refs', () => {
    expect(findFileRefs('{"a":1}')).toEqual([])
    expect(findFileRefs(undefined)).toEqual([])
  })
})

describe('normalizeFileHint', () => {
  it('reads accept and size', () => {
    expect(normalizeFileHint({ accept: ' .csv ', maxSizeMb: 5 })).toEqual({ accept: '.csv', maxSizeMb: 5 })
    expect(normalizeFileHint(true)).toEqual({ accept: '', maxSizeMb: 0 })
    expect(normalizeFileHint({ maxSizeMb: -1 })).toEqual({ accept: '', maxSizeMb: 0 })
  })

  it('returns null without a hint', () => {
    expect(normalizeFileHint(undefined)).toBeNull()
    expect(normalizeFileHint('csv')).toBeNull()
  })
})

describe('acceptsFile', () => {
  it('matches extensions, exact and wildcard types', () => {
    expect(acceptsFile('.csv', { name: 'A.CSV', type: '' })).toBe(true)
    expect(acceptsFile('image/*', { name: 'x.png', type: 'image/png' })).toBe(true)
    expect(acceptsFile('text/csv', { name: 'x.txt', type: 'text/plain' })).toBe(false)
    expect(acceptsFile('', { name: 'x', type: '' })).toBe(true)
  })
})

describe('formatBytes', () => {
  it('formats sizes', () => {
    expect(formatBytes(0)).toBe('0 B')
    expect(formatBytes(1536)).toBe('1.5 KB')
    expect(formatBytes(5 * 1024 * 1024)).toBe('5.0 MB')
    expect(formatBytes(-1)).toBe('—')
  })
})

describe('resolveFileUrl', () => {
  it('keeps absolute storage URLs', () => {
    expect(resolveFileUrl('https://s3.example.com/b/k?X-Amz=1', '/api/v1')).toBe('https://s3.example.com/b/k?X-Amz=1')
  })

  it('puts the API signed URLs under the API base', () => {
    expect(resolveFileUrl('api/v1/files/blob?token=t', '/api/v1')).toBe('/api/v1/files/blob?token=t')
    expect(resolveFileUrl('api/v1/files/blob?token=t', '/milvaion/api/v1')).toBe('/milvaion/api/v1/files/blob?token=t')
    expect(resolveFileUrl('api/v1/files/blob?token=t', 'http://localhost:5000/api/v1/')).toBe('http://localhost:5000/api/v1/files/blob?token=t')
  })
})
