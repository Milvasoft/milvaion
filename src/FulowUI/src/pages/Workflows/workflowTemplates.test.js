import { describe, expect, it } from 'vitest'
import { groupTemplates, workflowOf } from './workflowTemplates'

const template = (id, category, extra = {}) => ({ id, category, name: id, description: '', needs: [], ...extra })

describe('groupTemplates', () => {
  it('lists categories in the order of the page, unknown ones last', () => {
    const groups = groupTemplates([template('a', 'new'), template('b', 'ai'), template('c', 'data'), template('d', 'ai')])

    expect(groups.map(g => [g.category, g.items.map(i => i.id)])).toEqual([['data', ['c']], ['ai', ['b', 'd']], ['new', ['a']]])
  })

  it('finds every word in the texts and the apps', () => {
    const groups = groupTemplates([template('Contact form', 'forms', { needs: ['slack'] }), template('Leave form', 'forms')], 'slack FORM')

    expect(groups.flatMap(g => g.items.map(i => i.id))).toEqual(['Contact form'])
  })
})

describe('workflowOf', () => {
  const source = {
    workflow: {
      name: 'Template',
      description: 'Text',
      isActive: true,
      steps: [
        { nodeType: 'Task', config: { inline: { workerId: 'http-worker-01', jobType: 'HttpRequestSenderJob' } }, input: { connector: { connection: 'slack', action: 'sendMessage' } } },
        { nodeType: 'Agent', config: { connection: 'default' } },
      ],
      edges: [],
    },
  }

  it('uses the worker and the connections of the project', () => {
    const workflow = workflowOf(source, {
      name: 'Mine',
      workers: [{ workerId: 'ext', metadata: { isExternal: true }, jobNames: ['HttpRequestSenderJob'] }, { workerId: 'http-2', jobNames: ['HttpRequestSenderJob'] }],
      connections: [{ connectorKey: 'slack', name: 'Old', isEnabled: false }, { connectorKey: 'slack', name: 'Team Slack', isEnabled: true }],
      aiConnections: [{ name: 'Claude', isEnabled: true }],
    })

    expect(workflow).toMatchObject({ name: 'Mine', description: 'Text', isActive: false })
    expect(workflow.steps[0].config.inline.workerId).toBe('http-2')
    expect(workflow.steps[0].input.connector.connection).toBe('Team Slack')
    expect(workflow.steps[1].config.connection).toBe('Claude')
  })

  it('keeps the values of the template where the project has none, and leaves the template alone', () => {
    const workflow = workflowOf(source)

    expect(workflow.steps[0].config.inline.workerId).toBe('http-worker-01')
    expect(workflow.steps[0].input.connector.connection).toBe('slack')
    expect(source.workflow.isActive).toBe(true)
  })
})
