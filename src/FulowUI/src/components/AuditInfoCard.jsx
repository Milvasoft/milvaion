import { useState, useRef, useEffect, useLayoutEffect } from 'react'
import { createPortal } from 'react-dom'
import { useTranslation } from 'react-i18next'
import { formatDate } from '../utils/dateUtils'
import Icon from './Icon'
import './AuditInfoCard.css'

function AuditInfoContent({ auditInfo }) {
  const { t } = useTranslation('components')

  return (
    <>
      <div className="audit-info-row">
        <span className="audit-info-label">
          <Icon name="person_add" size={16} />
          {t('audit.createdBy')}
        </span>
        <span className="audit-info-value">
          {auditInfo.creatorUserName || '-'}
        </span>
      </div>
      <div className="audit-info-row">
        <span className="audit-info-label">
          <Icon name="calendar_today" size={16} />
          {t('audit.createdAt')}
        </span>
        <span className="audit-info-value">
          {formatDate(auditInfo.creationDate)}
        </span>
      </div>
      <div className="audit-info-row">
        <span className="audit-info-label">
          <Icon name="edit" size={16} />
          {t('audit.lastModifiedBy')}
        </span>
        <span className="audit-info-value">
          {auditInfo.lastModifierUserName || '-'}
        </span>
      </div>
      <div className="audit-info-row">
        <span className="audit-info-label">
          <Icon name="update" size={16} />
          {t('audit.lastModifiedAt')}
        </span>
        <span className="audit-info-value">
          {formatDate(auditInfo.lastModificationDate)}
        </span>
      </div>
    </>
  )
}

function AuditInfoCard({ auditInfo, inline = false }) {
  const { t } = useTranslation('components')
  const [isOpen, setIsOpen] = useState(false)
  const [position, setPosition] = useState(null)
  const cardRef = useRef(null)
  const popoverRef = useRef(null)

  // The popover is drawn in <body> at a fixed place under the button, so a header card or any other
  // ancestor with `overflow: hidden` cannot cut it. It follows the button while the page scrolls or resizes.
  useLayoutEffect(() => {
    if (!isOpen || inline) return undefined

    const place = () => {
      const rect = cardRef.current?.getBoundingClientRect()
      if (!rect) return
      setPosition({ top: rect.bottom + 8, right: Math.max(8, window.innerWidth - rect.right) })
    }

    place()
    window.addEventListener('resize', place)
    window.addEventListener('scroll', place, true)

    return () => {
      window.removeEventListener('resize', place)
      window.removeEventListener('scroll', place, true)
    }
  }, [isOpen, inline])

  useEffect(() => {
    if (inline) return

    const handleClickOutside = (event) => {
      if (cardRef.current?.contains(event.target) || popoverRef.current?.contains(event.target)) return
      setIsOpen(false)
    }

    if (isOpen) {
      document.addEventListener('mousedown', handleClickOutside)
    }

    return () => {
      document.removeEventListener('mousedown', handleClickOutside)
    }
  }, [isOpen, inline])

  if (!auditInfo) return null

  if (inline) {
    return (
      <div className="audit-info-inline">
        <div className="audit-info-header">
          <Icon name="info" size={18} />
          <span>{t('audit.title')}</span>
        </div>
        <div className="audit-info-body">
          <AuditInfoContent auditInfo={auditInfo} />
        </div>
      </div>
    )
  }

  return (
    <div className="audit-info-wrapper" ref={cardRef}>
      <button
        className="audit-info-btn"
        onClick={() => setIsOpen(!isOpen)}
        title={t('audit.title')}
      >
        <Icon name="info" size={20} />
      </button>

      {isOpen && position && createPortal(
        <div
          ref={popoverRef}
          className="audit-info-popover"
          style={{ top: position.top, right: position.right }}
          role="dialog"
          aria-label={t('audit.title')}
        >
          <div className="audit-info-header">
            <Icon name="info" size={18} />
            <span>{t('audit.title')}</span>
          </div>
          <div className="audit-info-body">
            <AuditInfoContent auditInfo={auditInfo} />
          </div>
        </div>,
        document.body
      )}
    </div>
  )
}

export default AuditInfoCard
