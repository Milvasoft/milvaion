import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'

/** The dialog frame the projects page uses, in the look of the other settings forms. */
export function FormModal({ title, onClose, footer, wide = false, scope, children }) {
  const { t } = useTranslation()

  return (
    <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) onClose() }}>
      <div className={`form-modal projects-modal${wide ? ' is-wide' : ''}`} role="dialog" aria-modal="true" aria-label={title}>
        <div className="form-modal-header">
          <h2>{title}</h2>
          <button className="modal-close-btn" onClick={onClose} aria-label={t('common:actions.close')}>
            <Icon name="close" size={20} />
          </button>
        </div>
        <div className="form-modal-body" data-tour-scope={scope}>{children}</div>
        {footer && <div className="form-modal-footer">{footer}</div>}
      </div>
    </div>
  )
}

FormModal.propTypes = {
  title: PropTypes.string.isRequired,
  onClose: PropTypes.func.isRequired,
  footer: PropTypes.node,
  wide: PropTypes.bool,
  scope: PropTypes.string,
  children: PropTypes.node,
}

export function FormError({ message }) {
  if (!message) return null

  return <div className="form-error" role="alert"><Icon name="error" size={16} /><span>{message}</span></div>
}

FormError.propTypes = { message: PropTypes.string }
