import { useEffect } from 'react'
import { createPortal } from 'react-dom'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from './Icon'
import './Modal.css'

function Modal({
  isOpen, 
  onClose, 
  onConfirm, 
  title, 
  message, 
  type = 'info',
  confirmText,
  cancelText,
  showCancel = false,
  className = '', // Add className prop
  /**
   * An optional second action beside the confirm button.
   *
   * `{ label, icon?, onClick }`. It exists so a dialog that reports something the user
   * created can offer to take them to it - "job triggered" leading to the execution it
   * started. Without it those dialogs could only say an id out loud and leave the user to
   * find the record themselves.
   *
   * The dialog closes after it runs, like confirm does; navigating away with the modal
   * still mounted would leave the backdrop over the destination.
   */
  extraAction = null
}) {
  const { t } = useTranslation('components')

  useEffect(() => {
    const handleEscape = (e) => {
      if (e.key === 'Escape' && isOpen) {
        onClose()
      }
    }

    if (isOpen) {
      document.addEventListener('keydown', handleEscape)
      document.body.style.overflow = 'hidden'
    }

    return () => {
      document.removeEventListener('keydown', handleEscape)
      document.body.style.overflow = 'unset'
    }
  }, [isOpen, onClose])

  if (!isOpen) return null

  const getIcon = () => {
    switch (type) {
      case 'success':
        return 'check_circle'
      case 'warning':
        return 'warning'
      case 'error':
        return 'error'
      case 'confirm':
        return 'help'
      default:
        return 'info'
    }
  }

  const handleBackdropClick = (e) => {
    if (e.target === e.currentTarget) {
      onClose()
    }
  }

  const handleConfirm = () => {
    if (onConfirm) {
      onConfirm()
    }
    onClose()
  }

  // Rendered on the page body: inside a page, page rules such as `.role-list .modal-overlay` pull the dialog
  // under the side panel it was opened from.
  return createPortal(
    <div className="modal-overlay modal-overlay-dialog" onClick={handleBackdropClick}>
      <div className={`modal-content modal-${type} ${className}`} role="dialog" aria-modal="true" aria-label={title}> {/* ✅ Apply custom className */}
        <div className="modal-header">
          <div className="modal-icon">
            <Icon name={getIcon()} size={32} />
          </div>
          <h3 className="modal-title">{title}</h3>
          <button className="modal-close-btn" onClick={onClose} aria-label={t('common:actions.close')}>
            <Icon name="close" size={20} />
          </button>
        </div>
        
        <div className="modal-body">
          <p className="modal-message">{message}</p>
        </div>
        
        <div className="modal-footer">
          {showCancel && (
            <button className="modal-btn modal-btn-cancel" onClick={onClose}>
              {cancelText ?? t('common:actions.cancel')}
            </button>
          )}
          {extraAction && (
            <button
              className="modal-btn modal-btn-extra"
              onClick={() => {
                extraAction.onClick?.()
                onClose()
              }}
            >
              {extraAction.icon && <Icon name={extraAction.icon} size={16} />}
              {extraAction.label}
            </button>
          )}
          <button
            className={`modal-btn modal-btn-confirm modal-btn-${type}`}
            onClick={handleConfirm}
          >
            {confirmText ?? t('modal.ok')}
          </button>
        </div>
      </div>
    </div>
  , document.body)
}

Modal.propTypes = {
  isOpen: PropTypes.bool.isRequired,
  onClose: PropTypes.func.isRequired,
  onConfirm: PropTypes.func,
  title: PropTypes.string.isRequired,
  message: PropTypes.oneOfType([PropTypes.string, PropTypes.node]).isRequired,
  type: PropTypes.oneOf(['info', 'success', 'warning', 'error', 'confirm', 'custom']),
  confirmText: PropTypes.string,
  cancelText: PropTypes.string,
  showCancel: PropTypes.bool,
  className: PropTypes.string,
  extraAction: PropTypes.shape({
    label: PropTypes.string.isRequired,
    icon: PropTypes.string,
    onClick: PropTypes.func
  })
}

export default Modal
