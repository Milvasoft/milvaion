import { describe, expect, it } from 'vitest'
import {
  HTTP_JOB_TYPE, appJobData, appStepFields, appTypeId, appTypes, connectorCallOf, connectorKeyOf, httpWorkerOf, isAppTypeId, withConnectorCall,
} from './connectorSteps'
import { inlineConfig } from './inlineTasks'
import { NODE_TYPE, findSaveError, formFromApi, toPayload } from './workflowDoc'
import { hasServiceLogo } from '../../../components/ServiceLogo'

const instagram = {
  key: 'instagram',
  name: 'Instagram',
  version: 1,
  description: 'Comments and replies.',
  icon: 'photo_camera',
  actions: [
    {
      name: 'listComments',
      title: 'List comments',
      inputSchema: { type: 'object', required: ['mediaId'], properties: { mediaId: { type: 'string' }, limit: { type: 'integer' } } },
    },
    {
      name: 'replyToComment',
      title: 'Reply to comment',
      inputSchema: { type: 'object', required: ['commentId', 'message'], properties: { commentId: { type: 'string' }, message: { type: 'string' } } },
    },
  ],
}

const catalog = [
  { definition: { key: 'stripe', name: 'Stripe', actions: [{ name: 'listCharges', inputSchema: {} }] }, isBuiltIn: true },
  { definition: instagram, isBuiltIn: true },
  { definition: { key: 'empty', name: 'Empty', actions: [] }, isBuiltIn: false },
  { definition: { key: 'acme', name: 'Acme CRM', icon: 'hub', actions: [{ name: 'createLead', title: 'Create lead', inputSchema: {} }] }, isBuiltIn: false },
]

const workers = [
  { workerId: 'quartz', jobNames: [HTTP_JOB_TYPE], metadata: { isExternal: true } },
  { workerId: 'email-worker', jobNames: ['SendEmailJob'] },
  { workerId: 'http-worker-01', jobNames: ['HttpRequestSenderJob'] },
]

const step = (more = {}) => ({
  tempId: 's1', key: 'instagram', nodeType: NODE_TYPE.task, jobId: '', stepName: 'Instagram', order: 1, config: null, inputText: '',
  policy: null, delaySeconds: 0, positionX: 0, positionY: 0, ...more,
})

const appStep = () => {
  const { config, inputText } = appStepFields(instagram, workers)

  return step({ config: { ...config, app: 'instagram' }, inputText })
}

const doc = (steps) => ({ form: formFromApi({ name: 'W', isActive: true }), steps, edges: [], schemaText: '', notes: [] })

describe('app steps', () => {
  it('lists the connectors that have actions as apps, by name', () => {
    const types = appTypes(catalog)

    expect(types.map(type => type.id)).toEqual(['app:acme', 'app:instagram', 'app:stripe'])
    expect(types[1]).toMatchObject({ label: 'Instagram', service: 'instagram', categoryId: 'apps', value: NODE_TYPE.task, keyBase: 'Instagram' })
    expect(types[1].keywords).toContain('replyToComment')
    expect(types[1].keywords).toContain('Reply to comment')
    expect(types[0].icon).toBe('hub')
    expect(types[1].category).toBe('Apps')
    expect(appTypes(null)).toEqual([])
  })

  it('names apps apart from node types', () => {
    expect(appTypeId('gmail')).toBe('app:gmail')
    expect(isAppTypeId('app:gmail')).toBe(true)
    expect(isAppTypeId('task')).toBe(false)
    expect(isAppTypeId(undefined)).toBe(false)
  })

  it('runs on a worker of its own that has the HTTP job', () => {
    expect(httpWorkerOf(workers)).toBe('http-worker-01')
    expect(httpWorkerOf([workers[0], workers[1]])).toBe('')
    expect(httpWorkerOf(undefined)).toBe('')
  })

  it('starts with the first action and its required inputs', () => {
    const { config, inputText } = appStepFields(instagram, workers)

    expect(config).toEqual(inlineConfig('http-worker-01', HTTP_JOB_TYPE))
    expect(JSON.parse(inputText)).toEqual({ connector: { connection: '', action: 'listComments', version: 1 }, input: { mediaId: '' } })
    expect(appJobData(instagram, 'replyToComment', 'ig').connector).toEqual({ connection: 'ig', action: 'replyToComment', version: 1 })
  })

  it('reads the connector call of a step, and only of an inline HTTP step', () => {
    const call = connectorCallOf(appStep())

    expect(call).toMatchObject({ connection: '', action: 'listComments', version: 1, input: { mediaId: '' } })
    expect(connectorCallOf(step({ config: inlineConfig('w', 'SendEmailJob'), inputText: '{"connector":{}}' }))).toBeNull()
    expect(connectorCallOf(step({ config: inlineConfig('w', HTTP_JOB_TYPE), inputText: '{"url":"https://a.com"}' }))).toBeNull()
    expect(connectorCallOf(step({ config: inlineConfig('w', HTTP_JOB_TYPE), inputText: '{ not json' }))).toBeNull()
    expect(connectorCallOf(step({ inputText: '{"connector":{"connection":"x"}}' }))).toBeNull()
  })

  it('keeps the input when the connection changes, and starts afresh when the action does', () => {
    const filled = { ...appStep(), inputText: JSON.stringify({ connector: { connection: '', action: 'listComments', version: 1 }, input: { mediaId: '{{ trigger.event.id }}' } }) }

    const connected = connectorCallOf(withConnectorCall(filled, { connection: 'brand-ig' }, instagram))
    expect(connected).toMatchObject({ connection: 'brand-ig', action: 'listComments', input: { mediaId: '{{ trigger.event.id }}' } })

    const replying = withConnectorCall(withConnectorCall(filled, { connection: 'brand-ig' }, instagram), { action: 'replyToComment' }, instagram)
    expect(connectorCallOf(replying)).toMatchObject({ connection: 'brand-ig', action: 'replyToComment', input: { commentId: '', message: '' } })

    // The same action changes nothing.
    expect(withConnectorCall(filled, { action: 'listComments' }, instagram).inputText).toBe(JSON.stringify(JSON.parse(filled.inputText), null, 2))
    // Not an app step: left alone.
    const plain = step({ config: inlineConfig('w', 'Other') })
    expect(withConnectorCall(plain, { connection: 'x' }, instagram)).toBe(plain)
  })

  it('finds the connector of a connection', () => {
    const connections = [{ name: 'brand-ig', connectorKey: 'instagram' }, { name: 'ops', connectorKey: 'slack' }]

    expect(connectorKeyOf(connections, 'ops')).toBe('slack')
    expect(connectorKeyOf(connections, 'gone')).toBeNull()
    expect(connectorKeyOf(null, 'ops')).toBeNull()
  })

  it('saves as an inline Task that keeps its app', () => {
    const payload = toPayload(doc([appStep()]))

    expect(payload.steps[0].config).toEqual({ inline: { workerId: 'http-worker-01', jobType: HTTP_JOB_TYPE }, app: 'instagram' })
    expect(payload.steps[0].jobId).toBeNull()
    // A new app step has no connection yet: saving names it, and once one is picked nothing is missing.
    expect(findSaveError(doc([appStep()]))).not.toBeNull()
    const connected = appStep()
    const input = JSON.parse(connected.inputText)
    input.connector.connection = 'instagram-main'
    expect(findSaveError(doc([{ ...connected, inputText: JSON.stringify(input) }]))).toBeNull()
  })

  it('asks for a worker when no HTTP worker is online', () => {
    const { config, inputText } = appStepFields(instagram, [])

    expect(findSaveError(doc([step({ config, inputText })]))?.message).toBeTruthy()
  })

  it('has a logo for every built-in app', () => {
    for (const key of ['gmail', 'google-calendar', 'whatsapp', 'instagram', 'discord', 'notion', 'stripe', 'crewhall', 'slack', 'teams', 'telegram', 'google-chat', 'google-sheets', 'github', 'jira', 'webhook'])
      expect(hasServiceLogo(key), key).toBe(true)
  })
})
