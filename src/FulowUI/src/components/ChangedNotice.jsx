import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from './Icon'
import './ChangedNotice.css'

/** What is being edited was changed by the assistant while the editor has unsaved edits: the user chooses which to keep. */
function ChangedNotice({ onLoad, onKeep }) {
  const { t } = useTranslation('components')

  return (
    <div className="mv-changed" role="status">
      <Icon name="sync_problem" size={18} />
      <span>{t('changed.text')}</span>
      <button type="button" className="btn btn-secondary btn-sm" onClick={onKeep}>{t('changed.keep')}</button>
      <button type="button" className="btn btn-primary btn-sm" onClick={onLoad}>{t('changed.load')}</button>
    </div>
  )
}

ChangedNotice.propTypes = { onLoad: PropTypes.func.isRequired, onKeep: PropTypes.func.isRequired }

export default ChangedNotice
