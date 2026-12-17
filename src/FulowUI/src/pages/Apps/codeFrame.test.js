import { describe, expect, it } from 'vitest'
import { BRIDGE, CODE_TEMPLATES, FRAME_SANDBOX, bridgeCompletions, bridgeMessage, clampHeight, frameDocument } from './codeFrame'
import { newComponent, pageProblems, readsData, startsRuns, workflowsOf } from './appModel'

describe('code frame', () => {
  it('never lets the frame share the page origin or move the page', () => {
    expect(FRAME_SANDBOX).toContain('allow-scripts')
    expect(FRAME_SANDBOX).not.toContain('allow-same-origin')
    expect(FRAME_SANDBOX).not.toContain('allow-top-navigation')
  })

  it('puts the bridge before the code and the code in the body', () => {
    const doc = frameDocument('<p id="x">Hi</p>', { text: '#111', accent: 'red; } body { display: none' })

    expect(doc.indexOf('window.fulow')).toBeLessThan(doc.indexOf('<p id="x">'))
    expect(doc).toMatch(/<body><p id="x">Hi<\/p><\/body><\/html>$/)
    expect(doc).toContain('--fulow-text: #111;')
    expect(doc).toContain('display: flow-root', 'margins of the last child count in the height')
    expect(doc).not.toContain('display: none', 'a colour cannot end the style rule')
  })

  it('counts the lines of the code from its own first line', () => {
    const doc = frameDocument('<script>boom()</script>')
    const offset = Number(doc.match(/__fulowLineOffset=(\d+)/)[1])
    const bodyLine = doc.slice(0, doc.indexOf('<body>')).split('\n').length

    expect(offset).toBe(bodyLine - 1)
  })

  it('takes only bridge messages of its own frame', () => {
    const frame = {}
    const message = (data, source = frame) => bridgeMessage({ data, source }, frame)

    expect(message({ type: 'run', id: 1, [BRIDGE]: 1 })).toEqual({ type: 'run', id: 1, [BRIDGE]: 1 })
    expect(message({ type: 'log', text: 'x', [BRIDGE]: 1 })?.type).toBe('log')
    expect(message({ type: 'run', [BRIDGE]: 1 }, {})).toBeNull()
    expect(message({ type: 'run' })).toBeNull()
    expect(message({ type: 'navigate', [BRIDGE]: 1 })).toBeNull()
    expect(bridgeMessage({ data: { type: 'run', [BRIDGE]: 1 }, source: null }, null)).toBeNull()
  })

  it('keeps heights in range', () => {
    expect(clampHeight(10)).toBe(40)
    expect(clampHeight(5000)).toBe(2000)
    expect(clampHeight(301.2)).toBe(302)
    expect(clampHeight('x')).toBe(120)
  })

  it('offers the bridge and the actions as completions', () => {
    const labels = bridgeCompletions([{ name: 'save' }, { name: '' }]).map(c => c.label)

    expect(labels).toEqual(['fulow.onData', 'fulow.data', 'fulow.run', 'fulow.refresh', "fulow.run('save')"])
  })

  it('has templates that use the bridge', () => {
    expect(Object.keys(CODE_TEMPLATES)).toEqual(['blank', 'table', 'form', 'chart'])
    expect(CODE_TEMPLATES.form).toContain('fulow.run(')
    expect(CODE_TEMPLATES.table).toContain('fulow.onData(')
  })
})

describe('code components', () => {
  it('start with code and no workflow', () => {
    const code = newComponent('code', [])

    expect(code).toMatchObject({ id: 'code1', type: 'code', width: 12, workflowId: null })
    expect(code.code).toContain('fulow.onData')
    expect(startsRuns(code)).toBe(false)
    expect(readsData(code)).toBe(false)
  })

  it('read data only when they have a source of the API', () => {
    expect(readsData({ type: 'code', source: { kind: 'kv', key: 'k' } })).toBe(true)
    expect(readsData({ type: 'code', source: { kind: 'component', componentId: 'f' } })).toBe(false)
  })

  it('start runs with a workflow or actions', () => {
    expect(startsRuns({ type: 'code', workflowId: 'w' })).toBe(true)
    expect(startsRuns({ type: 'code', actions: [{ name: 'a', workflowId: 'w' }] })).toBe(true)
    expect(startsRuns({ type: 'table', workflowId: 'w' })).toBe(false)
    expect(workflowsOf([{ type: 'code', workflowId: 'a', actions: [{ name: 'x', workflowId: 'b' }] }])).toEqual(['a', 'b'])
  })

  it('name the problems of their code and actions', () => {
    const problems = pageProblems([{ id: 'c', type: 'code', code: ' ', actions: [{ name: 'go', workflowId: 'w' }, { name: 'go', workflowId: null }, { name: '1x', workflowId: 'w' }] }])

    expect(problems.map(p => p.key)).toEqual(['problems.code', 'problems.actionName', 'problems.workflow', 'problems.actionName'])
  })
})
