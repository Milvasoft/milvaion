import Icon from '../../components/Icon'
import { AiChangeList } from '../../components/AiDraft/AiDraftCard'
import { appDraftDiff } from '../../components/AiDraft/aiDraftDiff'
import { GRID_COLUMNS, cleanComponents, typeInfo } from './appModel'

/**
 * Reads an app page the assistant proposed: its components, checked by the server as a save checks them, shown in the
 * conversation as their changes and their grid. Returns the components for accepting, the problems and the summary.
 */
export function readAppDraft(draft, { components, workflows, jobs = [], t, ta }) {
  let value = null

  try {
    value = JSON.parse(draft.content)
  } catch {
    return { components: null, errors: [t('notJson')] }
  }

  const next = Array.isArray(value?.components) ? value.components : []
  const diff = appDraftDiff(cleanComponents(components), next)

  return {
    components: next,
    fullPage: value?.fullPage === true,
    errors: [],
    summary: (
      <div className="ad-ai-summary">
        <AiChangeList items={diff.components.map(c => ({ id: c.id, change: c.change, label: `${ta(`types.${c.type}`, { defaultValue: c.type })} · ${c.id}` }))} />
        <div className="ad-ai-grid" aria-label={t('pagePreview')}>
          {next.map(c => (
            <div key={c.id} className="ad-ai-cell" style={{ gridColumn: `span ${Math.max(1, Math.min(GRID_COLUMNS, Number(c.width) || GRID_COLUMNS))}` }}>
              <Icon name={typeInfo(c.type).icon} size={14} />
              <span>{c.title || (c.type === 'text' ? (c.text || '').slice(0, 40) : c.id)}</span>
              {c.workflowId && <small>{workflows.find(w => w.id === c.workflowId)?.name ?? c.workflowId}</small>}
              {c.jobId && <small>{jobs.find(j => j.id === c.jobId)?.displayName ?? c.jobId}</small>}
            </div>
          ))}
        </div>
      </div>
    ),
  }
}
