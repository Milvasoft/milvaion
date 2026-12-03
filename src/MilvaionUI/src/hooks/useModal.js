import { useState, useCallback } from 'react'
import { t } from '../i18n'

export function useModal() {
  const [modal, setModal] = useState(() => ({
    isOpen: false,
    title: '',
    message: '',
    type: 'info',
    confirmText: t('shared:modal.ok'),
    cancelText: t('common:actions.cancel'),
    showCancel: false,
    onConfirm: null,
    className: '',
    extraAction: null
  }))

  const closeModal = useCallback(() => {
    setModal(prev => ({ ...prev, isOpen: false }))
  }, [])

  const showModal = useCallback((messageOrConfig, title, confirmText, cancelText) => {
    return new Promise((resolve) => {
      let config
      if (typeof messageOrConfig === 'object' && messageOrConfig.message !== undefined) {
        config = messageOrConfig
      } else {
        config = {
          message: messageOrConfig,
          title: title || t('shared:modal.title'),
          confirmText: confirmText || t('shared:modal.ok'),
          cancelText: cancelText || t('common:actions.cancel'),
          showCancel: !!cancelText,
          type: 'custom'
        }
      }

      setModal({
        isOpen: true,
        title: config.title,
        message: config.message,
        type: config.type || 'custom',
        confirmText: config.confirmText || t('shared:modal.ok'),
        cancelText: config.cancelText || t('common:actions.cancel'),
        showCancel: config.showCancel !== undefined ? config.showCancel : !!config.cancelText,
        className: config.className || '',
        // A second action beside OK - see the prop's note in Modal.jsx.
        extraAction: config.extraAction || null,
        onConfirm: () => {
          if (config.onConfirm) config.onConfirm()
          resolve(true)
          closeModal()
        },
        onCancel: () => {
          resolve(false)
          closeModal()
        }
      })
    })
  }, [closeModal])

  const showAlert = useCallback((message, title = t('shared:modal.alert'), type = 'info') => {
    return showModal({
      title,
      message,
      type,
      confirmText: t('shared:modal.ok'),
      showCancel: false
    })
  }, [showModal])

  const showSuccess = useCallback((message, title = t('shared:modal.success')) => {
    return showAlert(message, title, 'success')
  }, [showAlert])

  const showError = useCallback((message, title = t('shared:modal.error')) => {
    return showAlert(message, title, 'error')
  }, [showAlert])

  const showWarning = useCallback((message, title = t('shared:modal.warning')) => {
    return showAlert(message, title, 'warning')
  }, [showAlert])

  const showConfirm = useCallback((message, title = t('common:actions.confirm'), confirmText = t('common:values.yes'), cancelText = t('common:values.no')) => {
    return new Promise((resolve) => {
      setModal({
        isOpen: true,
        title,
        message,
        type: 'confirm',
        confirmText,
        cancelText,
        showCancel: true,
        onConfirm: () => {
          resolve(true)
          closeModal()
        },
        onCancel: () => {
          resolve(false)
          closeModal()
        }
      })
    })
  }, [closeModal])

  return {
    modalProps: {
      isOpen: modal.isOpen,
      onClose: modal.onCancel || closeModal,
      onConfirm: modal.onConfirm,
      title: modal.title,
      message: modal.message,
      type: modal.type,
      confirmText: modal.confirmText,
      cancelText: modal.cancelText,
      showCancel: modal.showCancel,
      className: modal.className, // Pass className to modal
      extraAction: modal.extraAction
    },
    showModal,
    showAlert,
    showSuccess,
    showError,
    showWarning,
    showConfirm,
    closeModal
  }
}
