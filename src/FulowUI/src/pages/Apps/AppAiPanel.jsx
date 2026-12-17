import { useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'
import AiDraftPanel, { AiChangeList } from '../../components/AiDraft/AiDraftPanel'
import { appDraftDiff } from '../../components/AiDraft/aiDraftDiff'
import { GRID_COLUMNS, cleanComponents, typeInfo } from './appModel'

/**
 * An app page drafted with AI, in a panel from the right: the user describes the page, the draft comes back checked as
 * a save checks it, and is shown as its changes and its grid. Accepting puts it in the designer, unsaved, like any edit.
 */
function AppAiPanel({ components, workflows, jobs = [], onAccept, onClose }) {
  const { t } = useTranslation('aiDraft')
  const { t: ta } = useTranslation('apps')
  const [draft, setDraft] = useState(null)

  const onDraft = async (result) => {
    let value = null

    try {
      value = JSON.parse(result.content)
    } catch {
      setDraft(null)

      return { errors: [t('notJson')] }
    }

    const next = Array.isArray(value?.components) ? value.components : []
    const diff = appDraftDiff(cleanComponents(components), next)

    setDraft(next)

    return {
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

  return (
    <div className="modal-overlay ad-overlay" onClick={(e) => { if (e.target === e.currentTarget) onClose() }}>
      <div className="modal-content mv-panel ad-panel" role="dialog" aria-label={t('title.app')}>
        <div className="modal-header">
          <h2><Icon name="auto_awesome" size={20} /> {t('title.app')}</h2>
          <button className="modal-close-btn" onClick={onClose} aria-label={t('common:actions.close')}><Icon name="close" size={20} /></button>
        </div>
        <div className="modal-body">
          <AiDraftPanel
            kind="app"
            intro={t(components.length > 0 ? 'intro.appChange' : 'intro.app')}
            getCurrent={() => (components.length > 0 ? JSON.stringify({ components: cleanComponents(components) }) : '')}
            onDraft={onDraft}
            onAccept={() => { if (draft) onAccept(draft); setDraft(null) }}
            onDiscard={() => setDraft(null)}
          />
        </div>
      </div>
    </div>
  )
}

AppAiPanel.propTypes = {
  components: PropTypes.array.isRequired,
  workflows: PropTypes.array.isRequired,
  jobs: PropTypes.array,
  onAccept: PropTypes.func.isRequired,
  onClose: PropTypes.func.isRequired,
}

export default AppAiPanel
