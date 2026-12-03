import { describe, expect, it } from 'vitest'
import { runPath, schemaOfVersion, subWorkflowLabel, versionsOf } from './subWorkflows'

const workflow = {
  id: 'w',
  version: 3,
  inputSchema: { type: 'object', properties: { now: { type: 'string' } } },
  workflowVersions: [
    { version: 2, inputSchema: { type: 'object', properties: { before: { type: 'string' } } } },
    { version: 1 },
  ],
}

describe('schemaOfVersion', () => {
  it('reads the published schema, or that of an earlier version', () => {
    expect(schemaOfVersion(workflow, null).properties.now).toBeTruthy()
    expect(schemaOfVersion(workflow, 3).properties.now).toBeTruthy()
    expect(schemaOfVersion(workflow, 2).properties.before).toBeTruthy()
    expect(schemaOfVersion(workflow, 1)).toBeNull()
    expect(schemaOfVersion(workflow, 9)).toBeNull()
    expect(schemaOfVersion(null, 1)).toBeNull()
  })
})

describe('versionsOf', () => {
  it('lists the published version and the earlier ones, newest first, once each', () => {
    expect(versionsOf({ ...workflow, workflowVersions: [...workflow.workflowVersions, { version: 2 }] })).toEqual([3, 2, 1])
    expect(versionsOf({ version: 1 })).toEqual([1])
    expect(versionsOf(undefined)).toEqual([])
  })
})

describe('runPath', () => {
  it('opens a run under its workflow, or through its id alone', () => {
    expect(runPath('w', 'r')).toBe('/workflows/w/runs/r')
    expect(runPath(null, 'r')).toBe('/workflow-runs/r')
  })
})

describe('subWorkflowLabel', () => {
  it('names the workflow and the version it runs', () => {
    expect(subWorkflowLabel({ workflowId: 'w' }, 'Billing')).toBe('Billing · published')
    expect(subWorkflowLabel({ workflowId: 'w', version: 2 }, 'Billing')).toBe('Billing · v2')
    expect(subWorkflowLabel({ workflowId: 'w' }, undefined)).toBe('a workflow · published')
    expect(subWorkflowLabel({}, 'Billing')).toBeNull()
  })
})
