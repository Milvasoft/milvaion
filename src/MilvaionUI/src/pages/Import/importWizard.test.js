import { describe, expect, it } from 'vitest'
import {
  IMPORT_SOURCES,
  canContinue,
  defaultSelection,
  entityPath,
  filesProblem,
  groupByStatus,
  importRequest,
  initialWizardState,
  pastedFile,
  reportSummary,
  selectAll,
  selectedKeys,
  selectionSummary,
  stepsToFinish,
  toggleItem,
  withFile,
} from './importWizard'

const plan = {
  items: [
    { key: 'workflow:parent', kind: 'Workflow', status: 'NeedsAttention', action: 'Create', dependsOn: ['workflow:child'],
      workflow: { name: 'Parent', steps: [{ key: 'a', status: 'Converted' }, { key: 'b', status: 'NeedsAttention', notes: [{ message: 'Code node' }] }],
        children: [{ name: 'Parent / loop', steps: [{ key: 'c', status: 'NeedsAttention' }] }] } },
    { key: 'workflow:child', kind: 'Workflow', status: 'Converted', action: 'Create', dependsOn: [] },
    { key: 'job:same', kind: 'Job', status: 'Converted', action: 'Skip', dependsOn: [] },
    { key: 'job:changed', kind: 'Job', status: 'Converted', action: 'Update', dependsOn: [] },
    { key: 'job:reboot', kind: 'Job', status: 'Unsupported', action: 'None', dependsOn: [] },
  ],
  secrets: [
    { name: 'n8n-api', exists: false, items: ['workflow:parent'] },
    { name: 'n8n-old', exists: true, items: ['job:changed'] },
  ],
}

describe('the import wizard', () => {
  it('offers every source the API imports from', () => {
    expect(IMPORT_SOURCES.map(s => s.id)).toEqual(['N8n', 'Kestra', 'Crontab', 'Kubernetes', 'Hangfire', 'Quartz', 'Temporal'])
  })

  it('starts at the files when a known source is given, otherwise at the source', () => {
    expect(initialWizardState('Kestra').step).toBe('files')
    expect(initialWizardState('Nope').step).toBe('source')
    expect(initialWizardState().source).toBeNull()
  })

  it('goes on from each step only when it has what the next one needs', () => {
    expect(canContinue({ step: 'source', source: null })).toBe(false)
    expect(canContinue({ step: 'source', source: 'Crontab' })).toBe(true)
    expect(canContinue({ step: 'files', files: [{ name: 'a', content: '   ' }] })).toBe(false)
    expect(canContinue({ step: 'files', files: [{ name: 'a', content: '0 1 * * * true' }] })).toBe(true)
    expect(canContinue({ step: 'plan', plan: { items: [{ status: 'Unsupported' }] } })).toBe(false)
    expect(canContinue({ step: 'plan', plan })).toBe(true)
    expect(canContinue({ step: 'select', plan, selection: new Set() })).toBe(false)
    expect(canContinue({ step: 'select', plan, selection: new Set(['job:changed']) })).toBe(true)
  })

  it('refuses more files or bytes than the API takes', () => {
    expect(filesProblem([{ name: 'a', content: 'x' }])).toBeNull()
    expect(filesProblem(Array.from({ length: 201 }, (_, i) => ({ name: `${i}`, content: 'x' })))).toMatch(/200 files/)
    expect(filesProblem([{ name: 'big', content: 'x'.repeat(5 * 1024 * 1024 + 1) }])).toMatch(/5 MB/)
  })

  it('names pasted text after the source and replaces a file of the same name', () => {
    expect(pastedFile('{}', 'N8n').name).toBe('pasted.json')
    expect(pastedFile('x', 'Crontab').name).toBe('pasted.txt')

    const files = withFile([{ name: 'a', content: '1' }], { name: 'a', content: '2' })
    expect(files).toEqual([{ name: 'a', content: '2' }])
  })

  it('selects everything that changes, and nothing unsupported or unchanged', () => {
    expect([...defaultSelection(plan)].sort()).toEqual(['job:changed', 'workflow:child', 'workflow:parent'])
  })

  it('selects the workflows an item runs with it, and drops the items that need one that is dropped', () => {
    const withParent = toggleItem(plan, new Set(), 'workflow:parent')
    expect([...withParent].sort()).toEqual(['workflow:child', 'workflow:parent'])

    const withoutChild = toggleItem(plan, withParent, 'workflow:child')
    expect([...withoutChild]).toEqual([])

    expect([...toggleItem(plan, new Set(), 'job:reboot')]).toEqual([])
  })

  it('selects all and none', () => {
    expect(selectAll(plan, true).size).toBe(4)
    expect(selectAll(plan, false).size).toBe(0)
  })

  it('sends the selected keys in the order of the plan', () => {
    expect(selectedKeys(plan, new Set(['job:changed', 'workflow:parent', 'job:reboot']))).toEqual(['workflow:parent', 'job:changed'])
  })

  it('sums up what apply would do, with the secrets still to create', () => {
    expect(selectionSummary(plan, defaultSelection(plan))).toEqual({ total: 3, create: 2, update: 1, unchanged: 0, disabled: 1, missingSecrets: ['n8n-api'] })
  })

  it('groups items by status, attention first', () => {
    const groups = groupByStatus(plan.items)

    expect(Object.keys(groups)).toEqual(['NeedsAttention', 'Converted', 'Unsupported'])
    expect(groups.Converted).toHaveLength(3)
  })

  it('lists the steps to finish, in the loop bodies too', () => {
    expect(stepsToFinish(plan.items[0]).map(s => `${s.workflow}:${s.step.key}`)).toEqual(['Parent:b', 'Parent / loop:c'])
  })

  it('links applied items to the builder or the job', () => {
    expect(entityPath({ kind: 'Workflow', entityId: 'w1' })).toBe('/workflows/w1/builder')
    expect(entityPath({ kind: 'Job', entityId: 'j1' })).toBe('/jobs/j1')
    expect(entityPath({ kind: 'Job', entityId: null })).toBeNull()
  })

  it('counts a report', () => {
    const report = {
      items: [
        { result: 'Created', entityId: '1', isActive: true },
        { result: 'Created', entityId: '2', isActive: false },
        { result: 'Unchanged', entityId: '3', isActive: true },
        { result: 'Changed in Milvaion, left as it is', entityId: '4', isActive: true },
        { result: 'Not created', entityId: null, isActive: false },
      ],
    }

    expect(reportSummary(report)).toEqual({ created: 2, updated: 0, unchanged: 1, leftAlone: 1, notCreated: 1, disabled: 1 })
  })

  it('builds the request without empty files or options', () => {
    const request = importRequest({
      source: 'Hangfire',
      files: [{ name: 'a.csv', content: 'Key,Field,Value' }, { name: 'empty', content: '  ' }],
      options: { targetWorkerId: ' ported ', timeZoneId: '' },
    }, ['job:a'])

    expect(request).toEqual({ source: 'Hangfire', files: [{ name: 'a.csv', content: 'Key,Field,Value' }], options: { targetWorkerId: 'ported' }, keys: ['job:a'] })
  })
})
