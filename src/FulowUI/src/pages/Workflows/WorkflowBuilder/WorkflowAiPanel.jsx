import { useCallback } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../../../components/Icon'
import AiDraftPanel, { AiChangeList } from '../../../components/AiDraft/AiDraftPanel'
import { draftCanvas, isEmptyWorkflowDiff, workflowDraftDiff } from '../../../components/AiDraft/aiDraftDiff'
import aiDraftService from '../../../services/aiDraftService'
import jobService from '../../../services/jobService'
import { docToYaml, jobNamesIn, yamlToDoc } from './workflowYaml'
import { findSaveErrors, toPayload } from './workflowDoc'

/**
 * Drafting the workflow with AI, beside the canvas: a new workflow or a change of this one from the user's words, or a
 * fix of a failed step of a run. The draft is read like YAML the user typed, checked like a save, and drawn on the
 * canvas with its changes coloured (`onPreview`); it replaces the workflow only when the user accepts it, as one step
 * that can be undone.
 */
function WorkflowAiPanel({ doc, jobs, fix, newTempId, onJobResolved, onPreview, onAccept, onClose }) {
  const { t } = useTranslation('aiDraft')

  const jobName = useCallback((id) => jobs.find(j => j.id === id)?.displayName, [jobs])

  const onDraft = async (draft) => {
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

  return (
    <aside className="wfb-settings-bar wfb-ai-bar" aria-label={t('title.workflow')}>
      <div className="wfb-settings-head">
        <h2><Icon name="auto_awesome" size={18} /> {t(fix ? 'title.fix' : 'title.workflow')}</h2>
        <button type="button" className="wfb-config-close" onClick={onClose} title={t('common:actions.close')} aria-label={t('common:actions.close')}>
          <Icon name="close" size={18} />
        </button>
      </div>
      <AiDraftPanel
        key={fix ? `fix:${fix.occurrenceId}` : 'workflow'}
        kind={fix ? 'fix' : 'workflow'}
        occurrenceId={fix?.occurrenceId ?? null}
        stepKey={fix?.stepKey ?? null}
        intro={fix ? t('intro.fix', { step: fix.stepKey }) : t(doc.steps.length > 0 ? 'intro.change' : 'intro.workflow')}
        getCurrent={() => (doc.steps.length > 0 || fix ? docToYaml(doc, jobName) : '')}
        onDraft={onDraft}
        onAccept={onAccept}
        onDiscard={() => onPreview(null)}
      />
    </aside>
  )
}

WorkflowAiPanel.propTypes = {
  doc: PropTypes.object.isRequired,
  jobs: PropTypes.array.isRequired,
  fix: PropTypes.shape({ occurrenceId: PropTypes.string.isRequired, stepKey: PropTypes.string.isRequired }),
  newTempId: PropTypes.func.isRequired,
  onJobResolved: PropTypes.func.isRequired,
  onPreview: PropTypes.func.isRequired,
  onAccept: PropTypes.func.isRequired,
  onClose: PropTypes.func.isRequired,
}

export default WorkflowAiPanel
