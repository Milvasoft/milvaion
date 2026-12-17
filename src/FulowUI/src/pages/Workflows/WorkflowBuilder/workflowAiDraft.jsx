import { AiChangeList } from '../../../components/AiDraft/AiDraftCard'
import { draftCanvas, isEmptyWorkflowDiff, workflowDraftDiff } from '../../../components/AiDraft/aiDraftDiff'
import aiDraftService from '../../../services/aiDraftService'
import jobService from '../../../services/jobService'
import { jobNamesIn, yamlToDoc } from './workflowYaml'
import { findSaveErrors, toPayload } from './workflowDoc'

/**
 * Reads a workflow draft the assistant proposed: like YAML the user typed, checked like a save, and drawn on the canvas
 * with its changes coloured (`onPreview`). Returns the problems and a summary of the changes for the conversation; the
 * workflow is replaced only when the user accepts the draft, as one step that can be undone.
 */
export async function readWorkflowDraft(draft, { doc, jobs, newTempId, onJobResolved, onPreview, t }) {
  // Jobs the builder has not loaded yet are found by their names, as the YAML view does.
  const names = new Map(jobs.map(j => [j.displayName, j.id]))
  const missing = [...jobNamesIn(draft.content)].filter(name => !names.has(name))
  const found = await Promise.all(missing.map(name => jobService.getAll({ pageNumber: 1, rowCount: 20, searchTerm: name })
    .then(r => (r?.data?.data || r?.data || []).find(j => j.displayName === name))
    .catch(() => null)))

  for (const job of found.filter(Boolean)) {
    names.set(job.displayName, job.id)
    onJobResolved(job)
  }

  const read = yamlToDoc(draft.content, doc, { jobIdByName: name => names.get(name), newTempId })

  if (read.errors) {
    onPreview(null)

    return { errors: read.errors.map(e => (e.line ? t('line', { line: e.line, message: e.message }) : e.message)) }
  }

  const next = read.doc
  const errors = findSaveErrors(next).map(problem => problem.message)

  try {
    const response = await aiDraftService.validateWorkflow(toPayload(next))

    if (Array.isArray(response?.data)) errors.push(...response.data)
  } catch {
    errors.push(t('validateFailed'))
  }

  const diff = workflowDraftDiff(doc, next)

  onPreview({ doc: next, diff, canvas: draftCanvas(doc, next, diff) })

  const items = diff.steps.map(step => ({ id: step.key, change: step.change, label: step.name && step.name !== step.key ? `${step.name} (${step.key})` : step.key }))

  return {
    errors: [...new Set(errors)],
    summary: (
      <div className="wfb-ai-summary">
        {isEmptyWorkflowDiff(diff) ? <p className="aid-note">{t('noChanges')}</p> : <AiChangeList items={items} />}
        {(diff.edges.added.length > 0 || diff.edges.removed.length > 0) && (
          <p className="aid-note">{t('connections', { added: diff.edges.added.length, removed: diff.edges.removed.length })}</p>
        )}
        {diff.settings.length > 0 && <p className="aid-note">{t('settingsChanged', { count: diff.settings.length })}</p>}
      </div>
    ),
  }
}
