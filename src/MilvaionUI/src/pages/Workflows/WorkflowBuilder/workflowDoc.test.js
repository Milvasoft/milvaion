import { describe, expect, it } from 'vitest'
import {
  NODE_TYPE, connectionProblem, portsOf, defaultConfig, drawnPort, drawnPorts, drawnTarget, docFromApi, findCycle, findSaveError,
  formFromApi, isTempId, isValidKey, makeKey, nextOrder, parseInput, remapStepIds, storedPort, toPayload,
  upstreamSteps, withKey, withStep, without,
} from './workflowDoc'

const step = (tempId, more = {}) => ({
  tempId, key: tempId.replace('-', '_'), nodeType: 0, jobId: 'job', stepName: tempId, order: 1, config: null, inputText: '',
  policy: null, delaySeconds: 0, positionX: 0, positionY: 0, ...more,
})

const edge = (source, target, sourceHandle = null, more = {}) => ({
  id: `${source}>${target}:${sourceHandle}`, source, target, sourceHandle, targetHandle: null, label: '', order: 1, edgeConfigJson: null, ...more,
})

const form = formFromApi({ name: 'W', isActive: true })
const doc = (steps, edges = [], more = {}) => ({ form, steps, edges, schemaText: '', notes: [], ...more })
const condition = (id, more) => step(id, { nodeType: NODE_TYPE.condition, jobId: '', config: { expression: "{{ steps.a.status == 'Completed' }}" }, ...more })
const switchStep = (id, ports) => step(id, { nodeType: NODE_TYPE.switch, jobId: '', config: { cases: ports.map(port => ({ port, expression: '{{ true }}' })) } })

describe('ports', () => {
  it.each(Object.entries(NODE_TYPE))('gives every edge out of a %s node a handle to start from', (_name, nodeType) => {
    const node = step('n', { nodeType, config: defaultConfig(nodeType) })

    // Every port the node has, no port (its usual outcome, or any), and one an edge still names.
    for (const port of [...portsOf(node), null, 'gone']) {
      const handles = drawnPorts(node, [port]).map(p => p.id)

      expect(handles).toContain(drawnPort(node, port))
    }
  })

  it('draws the usual outcome for an edge without a port, and any for a branching node', () => {
    expect(drawnPort(step('a'), null)).toBe('success')
    expect(drawnPort(step('a', { nodeType: NODE_TYPE.merge }), null)).toBe('out')
    expect(drawnPort(condition('c'), null)).toBe('any')
    expect(drawnPort(step('a'), 'error')).toBe('error')
  })

  it('stores the usual outcome as no port', () => {
    expect(storedPort(step('a'), 'success')).toBeNull()
    expect(storedPort(step('a'), 'error')).toBe('error')
    expect(storedPort(step('a', { nodeType: NODE_TYPE.delay }), 'out')).toBeNull()
    expect(storedPort(condition('c'), 'any')).toBeNull()
    expect(storedPort(condition('c'), null)).toBe('true')
    expect(storedPort(switchStep('s', ['small']), null)).toBe('small')
  })

  it('draws a port only an edge still names, marked as missing', () => {
    expect(drawnPorts(switchStep('s', ['small']), ['gone', null])).toEqual([
      { id: 'small', valid: true }, { id: 'default', valid: true }, { id: 'gone', valid: false }, { id: 'any', valid: true },
    ])
  })

  it('gives a WaitForEvent node a received and a timeout port, and any for an edge without one', () => {
    const wait = step('w', { nodeType: NODE_TYPE.waitForEvent, jobId: '', config: { eventName: 'order.paid' } })

    expect(drawnPorts(wait, [])).toEqual([{ id: 'received', valid: true }, { id: 'timeout', valid: true }])
    expect(drawnPort(wait, null)).toBe('any')
    expect(storedPort(wait, null)).toBe('received')
    expect(storedPort(wait, 'timeout')).toBe('timeout')
    expect(defaultConfig(NODE_TYPE.waitForEvent)).toEqual({ eventName: '' })
  })

  it('gives an Approval node approved, rejected and timeout ports', () => {
    const approval = step('p', { nodeType: NODE_TYPE.approval, jobId: '', config: { title: 'Pay', approverRoles: ['finance'] } })

    expect(drawnPorts(approval, []).map(p => p.id)).toEqual(['approved', 'rejected', 'timeout'])
    expect(drawnPort(approval, null)).toBe('any')
    expect(storedPort(approval, null)).toBe('approved')
    expect(defaultConfig(NODE_TYPE.approval)).toEqual({ title: '', approverRoles: [] })
  })

  it('knows the two inputs of a merge and no other', () => {
    expect(drawnTarget(step('m', { nodeType: NODE_TYPE.merge }), 'input-2')).toBe('input-2')
    expect(drawnTarget(step('m', { nodeType: NODE_TYPE.merge }), 'x')).toBeNull()
    expect(drawnTarget(condition('c'), 'input')).toBeNull()
  })
})

describe('keys', () => {
  // The cases of WorkflowUpgraderTests.Key_ShouldBeASlugOfTheName.
  it.each([
    ['Load Data', 'load_data'], ['  Çağrı -- Gönder!  ', 'cagri_gonder'], ['IŞIK', 'isik'], ['2. step', 'step_2_step'],
    ['', 'step'], [null, 'step'], ['数据', 'step'],
  ])('%j becomes %s', (name, expected) => expect(makeKey(name, new Set())).toBe(expected))

  it('stay unique and valid', () => {
    const taken = new Set()

    for (let i = 0; i < 12; i++) {
      const key = makeKey('x'.repeat(80), taken)

      expect(isValidKey(key)).toBe(true)
      expect(taken.has(key)).toBe(false)
      taken.add(key)
    }
  })

  it('are renamed in every expression', () => {
    const before = doc([
      step('a', { key: 'load' }),
      step('b', { inputText: '{"id":"{{ steps.load.result.id }}"}' }),
      condition('c', { config: { expression: "{{ steps.load.status == 'Failed' }}", extra: 1 } }),
      switchStep('s', ['x']),
    ])
    const after = withKey(before, 'a', 'fetch')

    expect(after.steps[0].key).toBe('fetch')
    expect(JSON.parse(after.steps[1].inputText)).toEqual({ id: '{{ steps.fetch.result.id }}' })
    expect(after.steps[2].config).toEqual({ expression: "{{ steps.fetch.status == 'Failed' }}", extra: 1 })
    expect(after.steps[3].config).toBe(before.steps[3].config)
  })

  it('of a new step follow its name, until it is saved', () => {
    const before = doc([step('step-1', { key: 'task', keyAuto: true }), step('b', { key: 'send', inputText: '{"x":"{{ steps.task.result }}"}' })])
    const named = withStep(before, { ...before.steps[0], stepName: 'Send' })

    expect(named.steps[0].key).toBe('send_2')
    expect(JSON.parse(named.steps[1].inputText)).toEqual({ x: '{{ steps.send_2.result }}' })

    const saved = remapStepIds(named, new Map([['step-1', 'guid']]))

    expect(withStep(saved, { ...saved.steps[0], stepName: 'Other' }).steps[0].key).toBe('send_2')
  })
})

describe('graph', () => {
  it('finds a cycle and no false one', () => {
    expect(findCycle([edge('a', 'b'), edge('b', 'c'), edge('a', 'c'), edge('a', 'b', 'error')])).toBeNull()
    expect(findCycle([edge('x', 'a'), edge('a', 'b'), edge('b', 'c'), edge('c', 'a')]).sort()).toEqual(['a', 'b', 'c'])
    expect(findCycle([])).toBeNull()
  })

  it('refuses a loop, itself and a duplicate, but not another port', () => {
    const edges = [edge('a', 'b'), edge('b', 'c')]

    expect(connectionProblem(edges, { source: 'a', target: 'a' })).toMatch(/itself/)
    expect(connectionProblem(edges, { source: 'a', target: 'b', sourceHandle: null })).toMatch(/already/)
    expect(connectionProblem(edges, { source: 'a', target: 'b', sourceHandle: 'error' })).toBeNull()
    expect(connectionProblem(edges, { source: 'c', target: 'a' })).toMatch(/loop/)
    expect(connectionProblem(edges, { source: 'b', target: 'a' }, 'a>b:null')).toBeNull()
  })

  it('lists the steps before a step, the closest first, nodes too', () => {
    const steps = [step('a'), condition('c'), step('b'), step('d')]

    expect(upstreamSteps(steps, [edge('a', 'b'), edge('b', 'c'), edge('c', 'd', 'true')], 'd').map(s => s.tempId)).toEqual(['c', 'b', 'a'])
  })
})

describe('edits', () => {
  it('a removed step takes its edges, and removing nothing is no edit', () => {
    const before = doc([step('a'), step('b')], [edge('a', 'b')])

    expect(without(before, ['a'], []).edges).toEqual([])
    expect(without(before, ['zzz'], ['zzz'])).toBe(before)
  })

  it('another node type starts from its own configuration and ports', () => {
    const before = doc([step('a'), condition('c'), step('b')], [edge('a', 'c', null, { targetHandle: 'input' }), edge('c', 'b', 'false')])
    const after = withStep(before, { ...before.steps[1], nodeType: NODE_TYPE.switch })

    expect(after.steps[1].config).toEqual(defaultConfig(NODE_TYPE.switch))
    expect(after.edges.map(e => [e.sourceHandle, e.targetHandle])).toEqual([[null, null], ['case_1', null]])
  })

  it('a renamed case takes its connections along, a moved one keeps them, a removed one drops them', () => {
    const before = doc([switchStep('s', ['x', 'y']), step('a'), step('b')], [edge('s', 'a', 'x'), edge('s', 'b', 'y')])
    const withPorts = (...ports) => withStep(before, { ...before.steps[0], config: switchStep('s', ports).config }).edges.map(e => e.sourceHandle)

    expect(withPorts('small', 'y')).toEqual(['small', 'y'])
    expect(withPorts('y', 'x')).toEqual(['x', 'y'])
    expect(withPorts('y')).toEqual(['y'])
    expect(withPorts('x', 'y', 'z')).toEqual(['x', 'y'])
  })

  it('knows temporary ids', () => {
    expect(isTempId('step-12')).toBe(true)
    expect(isTempId('019d13f6-e0d5-7286-be33-945cdb1c83f7')).toBe(false)
  })

  it('counts on from the highest order', () => {
    expect(nextOrder([{ order: 10 }, { order: 3 }])).toBe(11)
    expect(nextOrder([])).toBe(1)
  })
})

describe('input text', () => {
  it.each([
    ['', { value: null }],
    ['  ', { value: null }],
    ['{"a":1}', { value: { a: 1 } }],
  ])('%j', (text, expected) => expect(parseInput(text)).toEqual(expected))

  it('keeps what is JSON but no object, and says it cannot be used', () => {
    expect(parseInput('"{not json"')).toEqual({ value: '{not json', error: 'It must be a JSON object.' })
    expect(parseInput('[1]').error).toBeTruthy()
    expect(parseInput('{').error).toBeTruthy()
  })
})

describe('save checks', () => {
  const ok = step('a', { key: 'a' })
  const errorOf = (steps, edges) => findSaveError(doc(steps, edges))?.message ?? null
  const delay = (config) => step('d', { nodeType: NODE_TYPE.delay, jobId: '', config })
  const wait = (config) => step('w', { nodeType: NODE_TYPE.waitForEvent, jobId: '', config })
  const each = (config) => step('f', { nodeType: NODE_TYPE.forEach, jobId: '', config: { workflowId: '0193a0b0-0000-7000-8000-000000000001', items: '{{ input.orders }}', concurrency: 3, ...config } })
  const sub = (config) => step('s', { nodeType: NODE_TYPE.subWorkflow, jobId: '', config: { workflowId: '0193a0b0-0000-7000-8000-000000000001', ...config } })
  const approval = (config) => step('p', { nodeType: NODE_TYPE.approval, jobId: '', config: { title: 'Pay', approverRoles: ['finance'], ...config } })

  it('accept a workflow of every node type', () => {
    const steps = [
      ok, condition('c'), switchStep('s', ['x']), step('m', { nodeType: NODE_TYPE.merge, jobId: '', config: null }), delay({ seconds: 5 }),
      wait({ eventName: 'order.paid', correlation: '{{ input.orderId }}', timeoutSeconds: 3600 }),
      approval({ message: 'Invoice', form: { type: 'object' }, channels: ['Finance'], timeoutSeconds: 60 }),
      { ...approval({ approverRoles: [], allowLinkDecision: true, channels: ['Finance'] }), tempId: 'q', key: 'q' },
    ]

    expect(errorOf(steps, [edge('a', 'c'), edge('c', 's', 'true'), edge('c', 'm', 'false'), edge('s', 'm', 'x'), edge('m', 'd'), edge('d', 'w')])).toBeNull()
  })

  it('stop an app step without a connection from being published, not from being drafted', () => {
    const app = (connection) => step('a', {
      key: 'a', jobId: '', config: { inline: { workerId: 'http-worker', jobType: 'HttpRequestSenderJob' } },
      inputText: JSON.stringify({ connector: { connection, action: 'list', version: 1 }, input: {} }),
    })

    expect(errorOf([app('')])).toMatch(/App step "a" has no connection/)
    expect(errorOf([app('  ')])).toMatch(/no connection/)
    expect(errorOf([app('crm')])).toBeNull()
    expect(errorOf([app('{{ input.connection }}')])).toBeNull()
    expect(findSaveError(doc([app('')]), { draft: true })).toBeNull()
  })

  it.each([
    ['no name', [step('a', { stepName: ' ' })], /needs a name/],
    ['no job', [step('a', { jobId: '' })], /no job/],
    ['bad key', [step('a', { key: 'A b' })], /needs a key/],
    ['same key', [step('a', { key: 'k' }), step('b', { key: 'k' })], /more than one/],
    ['bad input', [step('a', { inputText: '[1]' })], /input/],
    ['empty condition', [condition('c', { config: { expression: ' ' } })], /one expression/],
    ['condition without config', [condition('c', { config: null })], /one expression/],
    ['two expressions', [condition('c', { config: { expression: '{{ a }} {{ b }}' } })], /one expression/],
    ['no cases', [switchStep('s', [])], /at least one case/],
    ['bad port', [switchStep('s', ['A'])], /port name/],
    ['default port', [switchStep('s', ['default'])], /twice/],
    ['same port', [switchStep('s', ['x', 'x'])], /twice/],
    ['null case', [step('s', { nodeType: NODE_TYPE.switch, config: { cases: [null] } })], /port name/],
    ['merge count', [step('m', { nodeType: NODE_TYPE.merge, config: { mode: 'count', count: 1 } })], /count from 1/],
    ['delay of nothing', [delay({})], /either/],
    ['delay of both', [delay({ seconds: 1, until: 'x' })], /either/],
    ['negative delay', [delay({ seconds: -1 })], /not negative/],
    ['delay text', [delay({ seconds: 'soon' })], /one expression/],
    ['empty date', [delay({ until: ' ' })], /date/],
    ['event without a name', [wait({ eventName: ' ' })], /name of the event/],
    ['event without config', [wait(null)], /name of the event/],
    ['event name expression', [wait({ eventName: '{{ input.x }}' })], /without expressions/],
    ['long event name', [wait({ eventName: 'e'.repeat(101) })], /100/],
    ['correlation number', [wait({ eventName: 'e', correlation: 5 })], /correlation/],
    ['zero timeout', [wait({ eventName: 'e', timeoutSeconds: 0 })], /timeout of 1/],
    ['timeout over a year', [wait({ eventName: 'e', timeoutSeconds: 366 * 24 * 3600 + 1 })], /timeout of 1/],
    ['approval without a title', [approval({ title: ' ' })], /needs a title/],
    ['approval nobody answers', [approval({ approverRoles: [] })], /approver roles, or answers through links/],
    ['approval links without a channel', [approval({ approverRoles: [], allowLinkDecision: true })], /approver roles, or answers through links/],
    ['approval links with no channels', [approval({ approverRoles: [], allowLinkDecision: true, channels: [] })], /approver roles, or answers through links/],
    ['approval with a blank role', [approval({ approverRoles: [' '] })], /roles that are names/],
    ['approval form not an object', [approval({ form: [] })], /JSON Schema object/],
    ['approval message not text', [approval({ message: 5 })], /message that is a text/],
    ['approval channels not names', [approval({ channels: 'Finance' })], /channels that are names/],
    ['approval timeout', [approval({ timeoutSeconds: 0 })], /timeout of 1/],
    ['sub-workflow without a workflow', [sub({ workflowId: '' })], /needs the workflow/],
    ['sub-workflow with an empty id', [sub({ workflowId: '00000000-0000-0000-0000-000000000000' })], /needs the workflow/],
    ['sub-workflow version 0', [sub({ version: 0 })], /version number/],
    ['sub-workflow timeout', [sub({ timeoutSeconds: 60 })], /own/],
    ['sub-workflow input', [{ ...sub({}), inputText: '[1]' }], /input/],
    ['for each without a list', [each({ items: '' })], /list as one expression/],
    ['for each with two expressions', [each({ items: '{{ a }} {{ b }}' })], /list as one expression/],
    ['for each without a workflow', [each({ workflowId: '' })], /needs the workflow/],
    ['for each concurrency 0', [each({ concurrency: 0 })], /concurrency of 1 to 50/],
    ['for each concurrency 51', [each({ concurrency: 51 })], /concurrency of 1 to 50/],
    ['for each timeout', [each({ timeoutSeconds: 5 })], /own/],
    ['attempts', [step('a', { policy: { maxAttempts: 0 } })], /attempts/],
    ['wait', [step('a', { policy: { maxAttempts: 1, backoffSeconds: 700000 } })], /wait/],
    ['time limit', [step('a', { policy: { maxAttempts: 1, timeoutSeconds: 0 } })], /time limit/],
  ])('refuse %s', (_name, steps, expected) => expect(errorOf(steps)).toMatch(expected))

  it('refuse a connection at a port that is gone, and a loop', () => {
    expect(errorOf([ok, step('b', { key: 'b' })], [edge('a', 'b', 'nope')])).toMatch(/port "nope"/)
    expect(errorOf([ok, step('b', { key: 'b' })], [edge('a', 'b'), edge('b', 'a')])).toMatch(/loop/)
  })

  it('name the step to open', () => {
    expect(findSaveError(doc([ok, step('b', { key: 'b', jobId: '' })])).stepId).toBe('b')
  })
})

/* ── Round trip ──────────────────────────────────────────────────────────── */

// What WorkflowDefinitionBuilder stores from a request, as the detail endpoint would return it.
function store(payload, steps) {
  const known = new Map(steps.map(s => [s.id, s]))

  return {
    steps: payload.steps.map(s => {
      const isTask = s.nodeType === 0

      return {
        ...known.get(s.tempId),
        id: s.tempId, key: s.key, nodeType: s.nodeType, jobId: isTask ? s.jobId : null, stepName: s.stepName, order: s.order,
        config: s.config, input: isTask ? s.input : null, policy: isTask ? s.policy : null, delaySeconds: s.delaySeconds,
        positionX: s.positionX, positionY: s.positionY,
      }
    }),
    edges: payload.edges.map(e => ({
      sourceStepId: e.sourceTempId, targetStepId: e.targetTempId, sourcePort: e.sourcePort, targetPort: e.targetPort,
      label: e.label, order: e.order, edgeConfigJson: e.edgeConfigJson,
    })),
  }
}

const open = docFromApi

const ids = [1, 2, 3, 4, 5, 6].map(n => `019d13f6-e0d5-7286-be33-945cdb1c83f${n}`)

const apiStep = (index, more) => ({
  id: ids[index], nodeType: 0, jobId: '0195f0c2-0000-7000-8000-000000000001', jobDisplayName: 'Job', workerId: 'w', jobNameInWorker: 'J',
  stepName: `Step ${index}`, order: index * 10, key: `step_${index}`, config: null, input: null, policy: null, delaySeconds: 0,
  positionX: index * 300.5, positionY: 40, ...more,
})

const apiEdge = (from, to, more = {}) => ({
  sourceStepId: ids[from], targetStepId: ids[to], sourcePort: null, targetPort: null, label: null, order: 0, edgeConfigJson: null, ...more,
})

const v2 = {
  id: 'wf', name: 'Nightly export', description: 'Line one\nline two', tags: 'etl,nightly', isActive: true, failureStrategy: 1,
  maxStepRetries: 2, maxRetryAfter: 10, timeoutSeconds: 600, cronExpression: '0 0 2 * * *',
  inputSchema: { type: 'object', properties: { id: { type: 'string' } } }, notes: [{ text: 'note', color: 'kept' }, 'not one of ours', { text: 'placed', x: 1.5, y: -3, width: 300, height: 90 }],
  steps: [
    apiStep(0, {
      key: 'load',
      input: {
        url: 'https://example.com/{{ run.id }}', nested: { list: [1, 'two', null, { deep: '{{ input.id }}' }], flag: false },
        password: '{{secret:db-password}}', unicode: 'şğı "quoted" \\ back', '10': 'numeric name', empty: {}, none: null,
      },
      policy: { maxAttempts: 5, backoff: 'exponential', backoffSeconds: 10, maxBackoffSeconds: 300, timeoutSeconds: 60, retryOn: 'transient' },
      delaySeconds: 15,
    }),
    apiStep(1, { nodeType: 3, jobId: null, config: { cases: [{ port: 'small', expression: '{{ steps.load.result.count < 10 }}', note: 'kept' }], custom: true } }),
    apiStep(2, { nodeType: 4, jobId: null, config: { until: '{{ steps.load.result.publishAt }}' }, delaySeconds: 3 }),
    apiStep(3, { nodeType: 2, jobId: null, config: { mode: 'count', count: 2 } }),
    apiStep(4, { policy: { maxAttempts: 1, backoff: 'fixed', backoffSeconds: 0, retryOn: 'any' }, input: {} }),
    apiStep(5, { nodeType: 4, jobId: null, config: { seconds: '{{ steps.load.result.wait }}' } }),
  ],
  edges: [
    apiEdge(0, 1, { order: 5 }),
    apiEdge(1, 2, { sourcePort: 'small', label: 'few', order: 7 }),
    apiEdge(1, 5, { sourcePort: 'default', order: 8 }),
    apiEdge(1, 3, { order: 9 }),
    apiEdge(2, 3, { sourcePort: 'out', targetPort: 'input-1', order: 10 }),
    apiEdge(5, 3, { targetPort: 'input-2', order: 11 }),
    apiEdge(0, 4, { sourcePort: 'error', label: ' spaced ', edgeConfigJson: '{"x":1}', order: 12 }),
    apiEdge(3, 4, { targetPort: 'anything', order: 13 }),
  ],
}

// What WorkflowUpgrader makes of version 1 steps; the texts are those its own tests expect.
const upgradedV1 = {
  id: 'wf', name: 'Old one', description: null, tags: null, isActive: false, failureStrategy: 0, maxStepRetries: 0, maxRetryAfter: 10,
  timeoutSeconds: null, cronExpression: null, inputSchema: null, notes: null,
  steps: [
    apiStep(0, { key: 'veri_indir', stepName: 'Veri ındir', delaySeconds: 5 }),
    apiStep(1, { key: 'check', nodeType: 1, jobId: null, stepName: 'Check', config: { expression: "{{ (steps.veri_indir.status == 'Completed') }}" } }),
    apiStep(2, {
      key: 'check_2', stepName: 'Check', input: {
        amount: "{{ steps.veri_indir.result['total'] }}", order: { title: "{{ steps.veri_indir.result['item']['name'] }}" },
        v: "{{ steps.veri_indir.result['it\\'s'] }}", t: "Hi {{ '{{' }}name}}, {{secret:db}} {{ '{{' }}{x}}}",
      },
    }),
    apiStep(3, { key: 'merge', nodeType: 2, jobId: null, config: null }),
    // What could not be converted is kept, and fails the step.
    apiStep(4, { key: 'broken', input: '{not json' }),
    apiStep(5, { key: 'gate', nodeType: 1, jobId: null, config: { expression: 'nonsense' } }),
  ],
  edges: [
    apiEdge(0, 1, { targetPort: 'input' }),
    apiEdge(1, 2, { sourcePort: 'true', label: 'On Success' }),
    apiEdge(1, 4, { sourcePort: 'false' }),
    apiEdge(2, 3, { targetPort: 'input-1' }),
    apiEdge(4, 3, { targetPort: 'input-2' }),
    apiEdge(3, 5),
  ],
}

describe('a save', () => {
  it('is refused with an input schema that is not one', () => {
    expect(findSaveError(doc([], [], { schemaText: '[1]' })).inSettings).toBe(true)
  })

  it('sends the input of a Task and a Sub-workflow, and of no other node', () => {
    const steps = [
      step('a', { inputText: '{"x": 1}' }),
      step('s', { nodeType: NODE_TYPE.subWorkflow, jobId: 'job', config: { workflowId: '0193a0b0-0000-7000-8000-000000000001', version: 2 }, inputText: '{"id": "{{ steps.a.result.id }}"}' }),
      step('c', { nodeType: NODE_TYPE.condition, config: { expression: '{{ true }}' }, inputText: '{"y": 2}' }),
    ]
    const sent = toPayload(doc(steps)).steps

    expect(sent.map(s => s.input)).toEqual([{ x: 1 }, { id: '{{ steps.a.result.id }}' }, null])
    expect(sent[1].jobId).toBeNull()
    expect(sent[1].config).toEqual({ workflowId: '0193a0b0-0000-7000-8000-000000000001', version: 2 })
  })

  it('gives a ForEach done and error ports, a default config, and sends its input', () => {
    const each = step('f', { nodeType: NODE_TYPE.forEach, config: { workflowId: '0193a0b0-0000-7000-8000-000000000001', items: '{{ input.orders }}', concurrency: 3 }, inputText: '{"orderId": "{{ item.id }}", "position": "{{ index }}"}' })

    expect(drawnPorts(each, []).map(p => p.id)).toEqual(['done', 'error'])
    expect(storedPort(each, 'done')).toBeNull()
    expect(defaultConfig(NODE_TYPE.forEach)).toEqual({ workflowId: '', items: '', concurrency: 5 })
    expect(toPayload(doc([each])).steps[0].input).toEqual({ orderId: '{{ item.id }}', position: '{{ index }}' })
    expect(findSaveError(doc([each]))).toBeNull()
  })

  it('gives an Agent success and error ports, a safe default, and sends its input', () => {
    const agent = step('g', { nodeType: NODE_TYPE.agent, config: { connection: 'main', instructions: 'Do it.', tools: [] }, inputText: '{"orders": "{{ input.orders }}"}' })

    expect(drawnPorts(agent, []).map(p => p.id)).toEqual(['success', 'error'])
    expect(defaultConfig(NODE_TYPE.agent).approveTools).toBeUndefined()
    expect(toPayload(doc([agent])).steps[0].input).toEqual({ orders: '{{ input.orders }}' })
    expect(findSaveError(doc([agent]))).toBeNull()
    expect(findSaveError(doc([{ ...agent, config: { connection: 'main', instructions: 'Use {{ input.x }}' } }])).message).toMatch(/expressions/)
  })

  it('keeps exposeAsTool through opening and saving', () => {
    expect(formFromApi({ name: 'W', exposeAsTool: true }).exposeAsTool).toBe(true)
    expect(toPayload(doc([], [], { form: { ...form, exposeAsTool: true } })).exposeAsTool).toBe(true)
    expect(toPayload(doc([])).exposeAsTool).toBe(false)
  })

  it('gives a Sub-workflow the success and error ports of a Task', () => {
    const sub = step('s', { nodeType: NODE_TYPE.subWorkflow, config: {} })

    expect(drawnPorts(sub, []).map(p => p.id)).toEqual(['success', 'error'])
    expect(storedPort(sub, 'success')).toBeNull()
    expect(defaultConfig(NODE_TYPE.subWorkflow)).toEqual({ workflowId: '' })
  })
})

describe.each([['a version 2 definition', v2], ['an upgraded version 1 definition', upgradedV1]])('opening and saving %s', (_name, workflow) => {
  const payload = toPayload(open(workflow))

  it('loses nothing of its steps and edges', () => {
    const stored = store(payload, workflow.steps)

    expect(stored.steps).toEqual(workflow.steps)
    expect(stored.edges).toEqual(workflow.edges)
  })

  it('loses nothing of its settings', () => {
    for (const field of ['name', 'isActive', 'failureStrategy', 'maxStepRetries', 'maxRetryAfter', 'timeoutSeconds', 'cronExpression'])
      expect(payload[field]).toEqual(workflow[field])

    expect(payload.description).toBe(workflow.description ?? '')
    expect(payload.tags).toBe(workflow.tags ?? '')
  })

  it('loses nothing of its input schema and notes', () => {
    expect(payload.inputSchema).toEqual(workflow.inputSchema)
    expect(payload.notes).toEqual(workflow.notes)
  })

  it('sends every existing step with its key', () => {
    expect(payload.steps.map(s => s.key)).toEqual(workflow.steps.map(s => s.key))
  })

  it('is stable over a second round', () => {
    expect(toPayload(open({ ...workflow, ...store(payload, workflow.steps) }))).toEqual(payload)
  })
})

describe('opening', () => {
  it('a valid definition can be saved as it is', () => {
    expect(findSaveError(open(v2))).toBeNull()
  })

  it('one the upgrader could not convert is reported at its step, not repaired', () => {
    const opened = open(upgradedV1)

    expect(findSaveError(opened).stepId).toBe(ids[4])
    expect(findSaveError({ ...opened, steps: opened.steps.filter(s => s.tempId !== ids[4]), edges: [] }).stepId).toBe(ids[5])
  })

  it('steps without a position are laid out, and the others stay', () => {
    const opened = open({ ...v2, steps: v2.steps.map((s, i) => i === 1 ? { ...s, positionX: null, positionY: null } : s) })

    expect(opened.steps[0].positionX).toBe(0)
    expect(opened.steps[1].positionX).toBeGreaterThan(0)
    expect(opened.steps[2].positionX).toBe(601)
  })

  it('input typed as JSON that is not valid is never sent as something else', () => {
    const opened = open(v2)

    opened.steps[0] = { ...opened.steps[0], inputText: '{"a":' }
    expect(findSaveError(opened).stepId).toBe(ids[0])
  })
})
