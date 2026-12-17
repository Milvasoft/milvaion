import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../Icon'
import './AiDraft.css'

/**
 * A draft the assistant proposed to the attached editor, in the conversation: what it does, what it changes as the
 * editor reads it, the problems its checks found, and accepting or discarding it. The editor shows the draft meanwhile;
 * accepting puts it in the editor, unsaved, like any edit.
 */
function AiDraftCard({ draft, onAccept, onDiscard, onCorrect, busy = false }) {
  const { t } = useTranslation('aiDraft')
  const open = draft.status === 'ready'
  const errors = draft.errors || []

  return (
    <div className={`aid-result aid-card is-${draft.status}`}>
      <div className="aid-card-head"><Icon name="auto_awesome" size={16} />{t(`card.${draft.status}`, { editor: draft.label })}</div>
      {draft.explanation && <div className="aid-explanation">{draft.explanation}</div>}

      {draft.status === 'checking' && <p className="aid-note"><Icon name="progress_activity" size={16} className="mv-spin" /> {t('checking')}</p>}

      {draft.summary}

      {open && (errors.length > 0 ? (
        <div className="aid-problems" role="alert">
          <div className="aid-problems-head"><Icon name="error" size={16} />{t('problems', { count: errors.length })}</div>
          <ul>{errors.map((problem, index) => <li key={index}>{problem}</li>)}</ul>
          <button type="button" className="aid-btn" onClick={() => onCorrect(errors)} disabled={busy}>
            <Icon name="build" size={17} />{t('askToCorrect')}
          </button>
        </div>
      ) : (
        <p className="aid-ok"><Icon name="check_circle" size={16} />{t('valid')}</p>
      ))}

      {open && (
        <div className="aid-row aid-row--end">
          <button type="button" className="aid-btn" onClick={onDiscard}>
            <Icon name="close" size={17} />{t('discard')}
          </button>
          <button type="button" className="aid-btn aid-btn--primary" onClick={onAccept} disabled={errors.length > 0} title={errors.length > 0 ? t('acceptBlocked') : undefined}>
            <Icon name="check" size={17} />{t('accept')}
          </button>
        </div>
      )}
    </div>
  )
}

AiDraftCard.propTypes = {
  draft: PropTypes.shape({
    status: PropTypes.oneOf(['checking', 'ready', 'accepted', 'discarded', 'replaced', 'closed']).isRequired,
    label: PropTypes.string,
    explanation: PropTypes.string,
    summary: PropTypes.node,
    errors: PropTypes.arrayOf(PropTypes.string),
  }).isRequired,
  onAccept: PropTypes.func.isRequired,
  onDiscard: PropTypes.func.isRequired,
  onCorrect: PropTypes.func.isRequired,
  busy: PropTypes.bool,
}

export default AiDraftCard

/** A list of changes: what changed, and how, coloured like the canvas. */
export function AiChangeList({ items }) {
  const { t } = useTranslation('aiDraft')

  if (items.length === 0) return <p className="aid-note">{t('noChanges')}</p>

  return (
    <ul className="aid-changes">
      {items.map(item => (
        <li key={`${item.change}:${item.id}`} className={`aid-change aid-change--${item.change}`}>
          <span className="aid-change-tag">{t(`change.${item.change}`)}</span>
          <span className="aid-change-name">{item.label}</span>
        </li>
      ))}
    </ul>
  )
}

AiChangeList.propTypes = {
  items: PropTypes.arrayOf(PropTypes.shape({ id: PropTypes.string.isRequired, label: PropTypes.node, change: PropTypes.string.isRequired })).isRequired,
}
