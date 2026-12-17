import { describe, expect, it } from 'vitest'
import { load } from 'js-yaml'
import { NODE_TYPE, docFromApi, toPayload } from './workflowDoc'
import { docToYaml, yamlToDoc } from './workflowYaml'

const JOBS = { j1: 'Load orders', j2: 'Fetch order', j3: 'Save order' }
const jobName = (id) => JOBS[id]
const jobIdByName = (name) => Object.entries(JOBS).find(([, n]) => n === name)?.[0]

let seq = 500
const options = { jobIdByName, newTempId: () => `step-${seq++}` }

const API = {
  name: 'Orders',
  description: 'Syncs orders',
  tags: 'sync,orders',
  isActive: true,
  failureStrategy: 1,
  maxRetryAfter: 10,
  cronExpression: '0 * * * *',
  timeZoneId: 'Europe/Istanbul',
  inputSchema: { type: 'object' },
  steps: [
    { id: 'a', key: 'load', stepName: 'Load', nodeType: 0, jobId: 'j1', order: 1, positionX: 0, positionY: 0, policy: { maxAttempts: 3, backoff: 'fixed', backoffSeconds: 5, retryOn: 'any' } },
    {
      id: 'b',
      key: 'each',
      stepName: 'Each',
      nodeType: 7,
      order: 2,
      positionX: 300,
      positionY: 0,
      config: {
        items: '{{ steps.load.output.items }}',
        body: {
          steps: [
            { id: '11111111-1111-4111-8111-111111111111', key: 'fetch', stepName: 'Fetch', nodeType: 0, jobId: 'j2', order: 1, positionX: 24, positionY: 150, input: { id: '{{ input.id }}' } },
            { id: '22222222-2222-4222-8222-222222222222', key: 'save', stepName: 'Save', nodeType: 0, jobId: 'j3', order: 2, positionX: 330, positionY: 150 },
          ],
          edges: [{ sourceStepId: '11111111-1111-4111-8111-111111111111', targetStepId: '22222222-2222-4222-8222-222222222222' }],
        },
      },
    },
    { id: 'c', key: 'done', stepName: 'done', nodeType: 2, order: 3, positionX: 700, positionY: 0, disabled: false },
  ],
  edges: [{ sourceStepId: 'a', targetStepId: 'b' }, { sourceStepId: 'b', targetStepId: 'c', sourcePort: 'error' }],
}

describe('workflow as YAML', () => {
  it('writes the fulow/v1 format of the CLI', () => {
    const value = load(docToYaml(docFromApi(API), jobName))

    expect(value).toMatchObject({ apiVersion: 'fulow/v1', kind: 'Workflow', metadata: { name: 'Orders' } })
    expect(value.spec).toMatchObject({
      description: 'Syncs orders',
      tags: ['sync', 'orders'],
      failureStrategy: 'ContinueOnFailure',
      schedule: { cron: '0 * * * *', timeZone: 'Europe/Istanbul' },
      inputSchema: { type: 'object' },
    })
    expect(value.spec.steps[0]).toEqual({
      key: 'load', name: 'Load', job: 'Load orders', policy: { maxAttempts: 3, backoff: 'fixed', backoffSeconds: 5, retryOn: 'any' }, position: { x: 0, y: 0 },
    })
    expect(value.spec.steps[1]).toMatchObject({ key: 'each', type: 'ForEach', config: { items: '{{ steps.load.output.items }}' } })
    expect(value.spec.steps[1].config.body).toBeUndefined()
    expect(value.spec.steps[1].body.steps.map(s => s.key)).toEqual(['fetch', 'save'])
    expect(value.spec.steps[1].body.edges).toEqual([{ from: 'fetch', to: 'save' }])
    expect(value.spec.steps[2]).toEqual({ key: 'done', type: 'Merge', position: { x: 700, y: 0 } })
    expect(value.spec.edges).toEqual([{ from: 'load', to: 'each' }, { from: 'each', to: 'done', fromPort: 'error' }])
  })

  it('reads back to the same document', () => {
    const doc = docFromApi(API)
    const result = yamlToDoc(docToYaml(doc, jobName), doc, options)

    expect(result.errors).toBeUndefined()
    expect(result.doc.steps).toEqual(doc.steps)
    expect(result.doc.edges).toEqual(doc.edges)
    expect(result.doc.form).toEqual(doc.form)
    expect(result.doc.schemaText).toBe(doc.schemaText)
    expect(toPayload(result.doc)).toEqual(toPayload(doc))
  })

  it('applies changes: a renamed workflow, a new step inside the body, a new edge', () => {
    const doc = docFromApi(API)
    const value = load(docToYaml(doc, jobName))

    value.metadata.name = 'Orders 2'
    value.spec.steps[1].body.steps.push({ key: 'log', job: 'Save order' })
    value.spec.steps[1].body.edges.push({ from: 'save', to: 'log' })

    const { doc: next, errors } = yamlToDoc(JSON.stringify(value), doc, options)

    expect(errors).toBeUndefined()
    expect(next.form.name).toBe('Orders 2')

    const log = next.steps.find(s => s.key === 'log')

    expect(log).toMatchObject({ parentId: 'b', jobId: 'j3', nodeType: NODE_TYPE.task })
    expect(log.tempId).toMatch(/^[0-9a-f-]{36}$/)
    expect(next.edges.some(e => e.source === '22222222-2222-4222-8222-222222222222' && e.target === log.tempId)).toBe(true)
    expect(toPayload(next).steps[1].config.body.steps).toHaveLength(3)
  })

  it('keeps a step of a body below the card of its box', () => {
    const doc = docFromApi(API)
    const value = load(docToYaml(doc, jobName))

    value.spec.steps[1].body.steps[0].position = { x: 0, y: 0 }

    const { doc: next } = yamlToDoc(JSON.stringify(value), doc, options)

    expect(next.steps.find(s => s.key === 'fetch')).toMatchObject({ positionX: 24, positionY: 150 })
    expect(next.steps.find(s => s.key === 'save')).toMatchObject({ positionX: 330, positionY: 150 })
  })

  it('gives a new top-level step a temporary id and removes what the YAML no longer has', () => {
    const doc = docFromApi(API)
    const value = load(docToYaml(doc, jobName))

    value.spec.steps = value.spec.steps.filter(s => s.key !== 'done')
    value.spec.edges = value.spec.edges.filter(e => e.to !== 'done')
    value.spec.steps.push({ key: 'wait', type: 'Delay', config: { seconds: 5 } })

    const { doc: next } = yamlToDoc(JSON.stringify(value), doc, options)

    expect(next.steps.map(s => s.key)).toEqual(['load', 'each', 'fetch', 'save', 'wait'])
    expect(next.steps.at(-1).tempId).toMatch(/^step-\d+$/)
    expect(next.edges).toHaveLength(2)
  })

  it('reports problems on their lines and changes nothing', () => {
    const doc = docFromApi(API)

    expect(yamlToDoc('apiVersion: fulow/v1\nkind: [', doc, options).errors[0].line).toBeGreaterThanOrEqual(2)

    const text = docToYaml(doc, jobName).replace('job: Fetch order', 'job: Nope').replace('type: Merge', 'type: Blender')
    const { errors } = yamlToDoc(text, doc, options)
    const lines = text.split('\n')

    expect(errors).toHaveLength(2)
    expect(lines[errors[0].line - 1]).toContain('fetch')
    expect(errors[0].message).toContain("'Nope'")
    expect(lines[errors[1].line - 1]).toContain('done')
    expect(errors[1].message).toContain("'Blender'")
  })

  it('refuses an edge to a step outside the body, a duplicate key and a TryCatch without a body', () => {
    const doc = docFromApi(API)
    const value = load(docToYaml(doc, jobName))

    value.spec.steps[1].body.edges.push({ from: 'save', to: 'done' })
    value.spec.steps.push({ key: 'load' }, { key: 'guard', type: 'TryCatch' })

    const messages = yamlToDoc(JSON.stringify(value), doc, options).errors.map(e => e.message)

    expect(messages).toEqual(expect.arrayContaining([
      expect.stringContaining("no step 'done' in this body"),
      "Step key 'load' is used twice.",
      expect.stringContaining('a TryCatch needs a body'),
    ]))
  })
})
