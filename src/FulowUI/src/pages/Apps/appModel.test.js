import { describe, expect, it } from 'vitest'
import {
  pinnedComponent,
  appUrl, clampRows, cellText, chartOf, cleanComponents, clampWidth, dependents, embedFrame, applyLayout, placeComponents, settle, sortByPlace, bottomOf,
  newComponent, nextId, pageProblems, readsData, rowsOf, splitList, tableOf, walkPath, workflowsOf, hasTarget, targetPatch, targetValue, startsRuns,
} from './appModel'

describe('app components', () => {
  it('gives new components free ids', () => {
    expect(nextId('text', [])).toBe('text1')
    expect(nextId('text', [{ id: 'text1' }, { id: 'text3' }])).toBe('text2')

    const form = newComponent('form', [{ id: 'form1' }])

    expect(form).toMatchObject({ id: 'form2', type: 'form', waitForResult: true })
    expect(newComponent('chart').source).toEqual({ kind: 'lastRun', workflowId: null })
  })

  it('places a new component where it was dropped, or under the others', () => {
    const page = [{ id: 'a', type: 'text', x: 0, y: 0, width: 12, height: 2 }, { id: 'b', type: 'table', x: 0, y: 2, width: 12, height: 7 }]

    expect(newComponent('button', page)).toMatchObject({ x: 0, y: 9, width: 3, height: 3 })
    expect(newComponent('button', page, { x: 11, y: 4 })).toMatchObject({ x: 9, y: 4 })
    expect(newComponent('form', [], { x: 2, y: 1 }, { width: 4, height: 5 })).toMatchObject({ x: 2, y: 1, width: 4, height: 5 })
  })

  it('keeps widths in the grid', () => {
    expect(clampWidth(0)).toBe(1)
    expect(clampWidth(20)).toBe(12)
    expect(clampWidth('5')).toBe(5)
    expect(clampWidth('x')).toBe(12)
  })

  it('leaves empty settings out when saving', () => {
    const [clean] = cleanComponents([{ id: 'c', type: 'table', title: '', width: 30, columns: [], source: { kind: 'kv', key: 'k', namespace: '' } }])

    expect(clean).toEqual({ id: 'c', type: 'table', x: 0, y: 0, width: 12, height: 7, autoHeight: true, source: { kind: 'kv', key: 'k' } })
  })

  it('finds what keeps a page from saving', () => {
    const problems = pageProblems([
      { id: 'f', type: 'form' },
      { id: 't', type: 'text', text: ' ' },
      { id: 'c', type: 'chart', source: { kind: 'component' }, xField: 'a', yFields: [] },
      { id: 'k', type: 'kv', key: 'count' },
    ])

    expect(problems.map(p => `${p.id}:${p.key}`)).toEqual(['f:problems.workflow', 't:problems.text', 'c:problems.component', 'c:problems.chart'])
  })

  it('lists the workflows of a page and what to read again after a run', () => {
    const components = [
      { id: 'form1', type: 'form', workflowId: 'w1' },
      { id: 'runs1', type: 'runs', workflowId: 'w1' },
      { id: 'table1', type: 'table', source: { kind: 'component', componentId: 'form1' } },
      { id: 'chart1', type: 'chart', source: { kind: 'lastRun', workflowId: 'w2' } },
      { id: 'kv1', type: 'kv', key: 'x' },
    ]

    expect(workflowsOf(components)).toEqual(['w1', 'w2'])
    expect(dependents(components, components[0]).map(c => c.id)).toEqual(['runs1', 'table1'])
    expect(components.filter(readsData).map(c => c.id)).toEqual(['runs1', 'chart1', 'kv1'])
  })
})

describe('app data', () => {
  it('makes rows of lists, objects and values', () => {
    expect(rowsOf([{ a: 1 }, 2])).toEqual([{ a: 1 }, { value: 2 }])
    expect(rowsOf({ total: 3, items: [{ a: 1 }] })).toEqual([{ a: 1 }])
    expect(rowsOf({ a: 1 })).toEqual([{ a: 1 }])
    expect(rowsOf(null)).toEqual([])
    expect(rowsOf('x')).toEqual([{ value: 'x' }])
  })

  it('makes a table with the columns asked for or every key', () => {
    expect(tableOf([{ a: 1, b: 2 }, { c: 3 }]).columns).toEqual(['a', 'b', 'c'])
    expect(tableOf([{ a: 1, b: 2 }], ['b']).columns).toEqual(['b'])
    expect(cellText({ x: 1 })).toBe('{"x":1}')
    expect(cellText(null)).toBe('')
    expect(cellText(false)).toBe('false')
  })

  it('makes chart points with numbers', () => {
    expect(chartOf([{ day: 'Mon', count: '4', other: 'x' }], 'day', ['count', 'other'])).toEqual([{ day: 'Mon', count: 4, other: 0 }])
  })
})

describe('app address', () => {
  it('builds the full address and an embed frame', () => {
    expect(appUrl('/a/tok', 'https://m.example.com', '')).toBe('https://m.example.com/a/tok')
    expect(appUrl('/a/tok', 'https://m.example.com', '/fulow')).toBe('https://m.example.com/fulow/a/tok')
    expect(appUrl('https://x.test/a/t', 'https://m.example.com', '')).toBe('https://x.test/a/t')
    expect(embedFrame('https://m.example.com/a/t', 'A "b"')).toContain('src="https://m.example.com/a/t?embed=1" title="A &quot;b&quot;"')
  })

  it('splits roles and sites typed in one box', () => {
    expect(splitList('admin, ops\nadmin\n\n')).toEqual(['admin', 'ops'])
  })
})

describe('results of a run with rows', () => {
  const result = { orders: { customer: 'Acme', total: 30, items: [{ no: 1, amount: 10 }, { no: 2, amount: 20 }] } }

  it('finds the rows inside a result keyed by step', () => {
    expect(rowsOf(result)).toEqual(result.orders.items)
  })

  it('reads a path from the top or inside each step result', () => {
    expect(walkPath(result, 'orders.items')).toEqual(result.orders.items)
    expect(walkPath(result, 'items')).toEqual(result.orders.items)
    expect(walkPath(result, 'total')).toBe(30)
    expect(walkPath(result, 'missing')).toBeNull()
    expect(walkPath(result, '')).toBe(result)
  })
})

describe('clampRows', () => {
  it('keeps a height of 1 to 30 rows and leaves an empty one to the content', () => {
    expect(clampRows(4)).toBe(4)
    expect(clampRows('7')).toBe(7)
    expect(clampRows(0)).toBe(1)
    expect(clampRows(99)).toBe(30)
    expect(clampRows('')).toBeNull()
    expect(clampRows(null)).toBeNull()
  })

  it('saves the height of any component; one without a height grows with its content', () => {
    const [text, table] = cleanComponents([
      { id: 'a', type: 'text', text: 'x', width: 6, height: 3 },
      { id: 'b', type: 'table', width: 6, height: null },
    ])
    expect(text).toMatchObject({ height: 3, x: 0, y: 0 })
    expect('autoHeight' in text).toBe(false)
    expect(table).toMatchObject({ height: 7, x: 6, y: 0, autoHeight: true })
  })
})

describe('job targets', () => {
  it('turns a choice into a workflow or a job and back', () => {
    expect(targetPatch('w:abc')).toEqual({ workflowId: 'abc', jobId: null })
    expect(targetPatch('j:xyz')).toEqual({ workflowId: null, jobId: 'xyz' })
    expect(targetPatch('')).toEqual({ workflowId: null, jobId: null })
    expect(targetValue({ jobId: 'xyz' })).toBe('j:xyz')
    expect(targetValue({ workflowId: 'abc' })).toBe('w:abc')
    expect(targetValue(null)).toBe('')
    expect(hasTarget({ jobId: 'x' })).toBe(true)
  })

  it('accepts a job wherever a workflow is asked for', () => {
    const components = [
      { id: 'form1', type: 'form', jobId: 'j1' },
      { id: 'runs1', type: 'runs', jobId: 'j1' },
      { id: 'table1', type: 'table', source: { kind: 'lastRun', jobId: 'j1' } },
      { id: 'other', type: 'runs', jobId: 'j2' },
      { id: 'code1', type: 'code', code: 'x', actions: [{ name: 'go', jobId: 'j2' }] },
    ]

    expect(pageProblems(components)).toEqual([])
    expect(startsRuns(components[0])).toBe(true)
    expect(dependents(components, components[0]).map(c => c.id)).toEqual(['runs1', 'table1'])
    expect(pageProblems([{ id: 'b', type: 'button' }]).map(p => p.key)).toEqual(['problems.workflow'])
  })
})

describe('placement', () => {
  it('lays out a page made before placement in rows, as it looked', () => {
    const placed = placeComponents([
      { id: 'a', type: 'text', width: 12 },
      { id: 'b', type: 'form', width: 6, height: 4 },
      { id: 'c', type: 'chart', width: 6 },
      { id: 'd', type: 'kv', width: 3 },
    ])

    expect(placed.map(c => [c.id, c.x, c.y, c.width, c.height, !!c.autoHeight])).toEqual([
      ['a', 0, 0, 12, 2, true], ['b', 0, 2, 6, 4, false], ['c', 6, 2, 6, 7, true], ['d', 0, 9, 3, 3, true],
    ])
  })

  it('keeps placed components and puts unplaced ones under them', () => {
    const list = [{ id: 'a', type: 'text', x: 3, y: 5, width: 6, height: 2 }]

    expect(placeComponents(list)).toBe(list)
    expect(placeComponents([...list, { id: 'b', type: 'kv', width: 3 }])[1]).toMatchObject({ x: 0, y: 7 })
    expect(bottomOf(list)).toBe(7)
  })

  it('takes the moves of the grid and sorts by reading order', () => {
    const list = [{ id: 'a', x: 0, y: 0, width: 6, height: 2 }, { id: 'b', x: 6, y: 0, width: 6, height: 2 }]

    expect(applyLayout(list, [{ i: 'a', x: 0, y: 0, w: 6, h: 2 }, { i: 'b', x: 6, y: 0, w: 6, h: 2 }])).toBe(list)

    const moved = applyLayout(list, [{ i: 'a', x: 0, y: 4, w: 12, h: 3 }, { i: 'b', x: 6, y: 0, w: 6, h: 2 }])

    expect(moved.map(c => c.id)).toEqual(['b', 'a'])
    expect(moved[1]).toMatchObject({ x: 0, y: 4, width: 12, height: 3 })
    expect(sortByPlace([{ id: 'r', x: 6, y: 1 }, { id: 'l', x: 0, y: 1 }, { id: 't', x: 9, y: 0 }]).map(c => c.id)).toEqual(['t', 'l', 'r'])
  })
})

describe('settle', () => {
  const page = [{ i: 'a', x: 0, y: 0, w: 6, h: 2 }, { i: 'b', x: 0, y: 2, w: 6, h: 3 }, { i: 'c', x: 6, y: 0, w: 6, h: 4 }]
  const saved = new Map(page.map(p => [p.i, p.y]))

  it('moves only what is in the way, just below the dragged one', () => {
    const dragged = page.map(p => (p.i === 'b' ? { ...p, y: 1 } : p))

    expect(settle(dragged, saved, 'b').map(p => [p.i, p.y])).toEqual([['a', 4], ['b', 1], ['c', 0]])
  })

  it('brings pushed components back when the drag moves on, so pushes never pile up', () => {
    const pushed = [{ i: 'a', x: 0, y: 30, w: 6, h: 2 }, { i: 'b', x: 6, y: 9, w: 6, h: 3 }, { i: 'c', x: 6, y: 40, w: 6, h: 4 }]

    expect(settle(pushed, saved, 'b').map(p => [p.i, p.y])).toEqual([['a', 0], ['b', 9], ['c', 0]])
  })

  it('takes overlapping components apart', () => {
    const overlapping = [{ i: 'a', x: 0, y: 0, w: 12, h: 3 }, { i: 'b', x: 4, y: 1, w: 4, h: 2 }]

    expect(settle(overlapping, new Map(), null).map(p => p.y)).toEqual([0, 3])
  })
})

describe('pinnedComponent', () => {
  it('turns a shown chart into a chart that reads the same tool, under the page', () => {
    const existing = [{ id: 'table1', type: 'table', x: 0, y: 0, width: 12, height: 4 }]
    const pinned = pinnedComponent({ kind: 'chart', title: 'Runs', tool: 'get_job_statistics', arguments: '{"days":7}', path: 'days', chartType: 'line', xField: 'day', yFields: ['failed'] }, existing)

    expect(pinned.type).toBe('chart')
    expect(pinned.y).toBe(4)
    expect(pinned.source).toEqual({ kind: 'tool', tool: 'get_job_statistics', arguments: '{"days":7}' })
    expect(pinned).toMatchObject({ title: 'Runs', path: 'days', chartType: 'line', xField: 'day', yFields: ['failed'] })
  })

  it('shows values as a table', () => {
    expect(pinnedComponent({ kind: 'kv', tool: 'get_overview' }).type).toBe('table')
  })
})
