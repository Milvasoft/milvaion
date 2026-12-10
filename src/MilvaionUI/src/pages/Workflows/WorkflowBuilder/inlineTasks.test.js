import { describe, expect, it } from 'vitest'
import {
  asExistingJob, inlineConfig, inlineFromJob, inlineTaskOf, inlineTaskProblem, isInlineTask, jobTypeOfStep, withInlineTask,
} from './inlineTasks'
import { NODE_TYPE, findSaveError, formFromApi, toPayload } from './workflowDoc'
import { nodeCatalog, nodeTypeOf, switchableTypes } from './nodeCatalog'

const step = (more = {}) => ({
  tempId: 's1', key: 'a', nodeType: NODE_TYPE.task, jobId: '', stepName: 'A', order: 1, config: null, inputText: '',
  policy: null, delaySeconds: 0, positionX: 0, positionY: 0, ...more,
})

const doc = (steps) => ({ form: formFromApi({ name: 'W', isActive: true }), steps, edges: [], schemaText: '', notes: [] })

describe('inline tasks', () => {
  it('tells an inline Task step from others', () => {
    expect(isInlineTask(step({ config: inlineConfig('w', 'Send') }))).toBe(true)
    expect(isInlineTask(step())).toBe(false)
    expect(isInlineTask(step({ nodeType: NODE_TYPE.condition, config: inlineConfig('w', 'Send') }))).toBe(false)
    expect(isInlineTask(step({ config: { inline: [] } }))).toBe(false)
  })

  it('reads the worker and job type', () => {
    expect(inlineTaskOf(step({ config: inlineConfig('w', 'Send') }))).toEqual({ workerId: 'w', jobType: 'Send' })
    expect(inlineTaskOf(step({ config: { inline: { workerId: 3 } } }))).toEqual({ workerId: '', jobType: '' })
    expect(inlineTaskOf(step())).toBeNull()
  })

  it('drops the job type and the routing when the worker changes', () => {
    const before = step({ config: { inline: { workerId: 'w', jobType: 'Send', routingPattern: 'w.*' }, other: 1 } })

    expect(withInlineTask(before, { workerId: 'x' }).config).toEqual({ inline: { workerId: 'x', jobType: '' }, other: 1 })
    expect(withInlineTask(before, { jobType: 'Other' }).config.inline).toEqual({ workerId: 'w', jobType: 'Other' })
    expect(withInlineTask(before, { jobType: 'Send' }).config.inline.routingPattern).toBe('w.*')
  })

  it('goes back to an existing job without the inline part', () => {
    expect(asExistingJob(step({ config: inlineConfig('w', 'Send'), jobId: 'owned' }))).toMatchObject({ config: null, jobId: '' })
    expect(asExistingJob(step({ config: { ...inlineConfig('w', 'Send'), x: 1 } }), 'j').config).toEqual({ x: 1 })
  })

  it('takes a job\'s worker, job type and data, with the step input winning', () => {
    const made = inlineFromJob(step({ jobId: 'j', inputText: '{"to":"{{ input.mail }}","options":{"html":true}}' }), {
      workerId: 'mail', jobType: 'Send', jobData: '{"to":"x@y","subject":"Hi","options":{"retry":2}}',
    })

    expect(made.jobId).toBe('')
    expect(made.config.inline).toEqual({ workerId: 'mail', jobType: 'Send' })
    expect(JSON.parse(made.inputText)).toEqual({ to: '{{ input.mail }}', subject: 'Hi', options: { retry: 2, html: true } })
  })

  it('names what is missing', () => {
    expect(inlineTaskProblem(step({ config: inlineConfig('', '') }))).toBe('inlineWorker')
    expect(inlineTaskProblem(step({ config: inlineConfig('w', ' ') }))).toBe('inlineJobType')
    expect(inlineTaskProblem(step({ config: inlineConfig('w', 'Send') }))).toBeNull()
    expect(inlineTaskProblem(step())).toBeNull()
  })

  it('finds the job type that describes a step', () => {
    expect(jobTypeOfStep(step({ config: inlineConfig('w', 'Send') }), [])).toBe('Send')
    expect(jobTypeOfStep(step({ jobId: 'j' }), [{ id: 'j', jobType: 'Load' }])).toBe('Load')
    expect(jobTypeOfStep(step(), [])).toBeNull()
  })

  it('saves an inline step without a job, but not one without a job type', () => {
    expect(findSaveError(doc([step({ config: inlineConfig('w', 'Send') })]))).toBeNull()
    expect(findSaveError(doc([step({ config: inlineConfig('w', '') })]))?.message).toMatch(/job type/)
    expect(findSaveError(doc([step()]))?.message).toBeTruthy()
  })

  it('sends the inline part in the configuration', () => {
    const payload = toPayload(doc([step({ config: inlineConfig('w', 'Send'), inputText: '{"a":1}' })]))

    expect(payload.steps[0].config).toEqual({ inline: { workerId: 'w', jobType: 'Send' } })
    expect(payload.steps[0].jobId).toBeNull()
  })

  it('offers the inline task in the palette but not as a type of its own', () => {
    const inline = nodeCatalog.find(type => type.inline)

    expect(inline.value).toBe(NODE_TYPE.task)
    expect(inline.label).toBe('Inline task')
    expect(switchableTypes().some(type => type.inline)).toBe(false)
    expect(nodeTypeOf(NODE_TYPE.task).id).toBe('task')
    expect(new Set(nodeCatalog.map(type => type.id)).size).toBe(nodeCatalog.length)
  })
})
