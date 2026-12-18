import { useState, useEffect, useCallback, useRef } from 'react'
import { useTranslation } from 'react-i18next'
import Icon from './Icon'
import notificationService from '../services/notificationService'
import { formatDateIntl, formatDateTimeIntl } from '../i18n/format'
import { safeLink } from '../utils/safeLink'
import './NotificationPanel.css'

function NotificationPanel({ isOpen, onClose }) {
  const { t } = useTranslation('components')
  const [notifications, setNotifications] = useState([])
  const [loading, setLoading] = useState(false)
  const [hasMore, setHasMore] = useState(true)
  const [pageIndex, setPageIndex] = useState(0)
  const [showDeleteConfirm, setShowDeleteConfirm] = useState(false)
  const panelRef = useRef(null)
  const PAGE_SIZE = 20

  const fetchNotifications = useCallback(async (page = 0, append = false) => {
    setLoading(true)
    try {
      const response = await notificationService.getNotifications({
        pageIndex: page,
        itemCount: PAGE_SIZE,
      })

      if (response?.isSuccess) {
        const items = response.data ?? []
        setNotifications(prev => append ? [...prev, ...items] : items)
        setHasMore(items.length >= PAGE_SIZE)
        setPageIndex(page)
      }
    } catch {
      // silently ignore
    } finally {
      setLoading(false)
    }
  }, [])

  useEffect(() => {
    if (isOpen) {
      setPageIndex(0)
      fetchNotifications(0)
    }
  }, [isOpen, fetchNotifications])

  useEffect(() => {
    const handleEscape = (e) => {
      if (e.key === 'Escape' && isOpen) onClose()
    }
    document.addEventListener('keydown', handleEscape)
    return () => document.removeEventListener('keydown', handleEscape)
  }, [isOpen, onClose])

  const handleMarkAllSeen = async () => {
    try {
      const response = await notificationService.markAsSeen({ markAll: true })
      if (response?.isSuccess) {
        setNotifications(prev =>
          prev.map(n => ({ ...n, seenDate: n.seenDate ?? new Date().toISOString() }))
        )
      }
    } catch {
      // silently ignore
    }
  }

  const handleMarkSeen = async (id) => {
    try {
      const response = await notificationService.markAsSeen({ notificationIdList: [id] })
      if (response?.isSuccess) {
        setNotifications(prev =>
          prev.map(n => n.id === id ? { ...n, seenDate: new Date().toISOString() } : n)
        )
      }
    } catch {
      // silently ignore
    }
  }

  const handleDelete = async (id) => {
    try {
      const response = await notificationService.deleteNotifications({ notificationIdList: [id] })
      if (response?.isSuccess) {
        setNotifications(prev => prev.filter(n => n.id !== id))
      }
    } catch {
      // silently ignore
    }
  }

  const handleDeleteAll = async () => {
    try {
      const response = await notificationService.deleteNotifications({ deleteAll: true })
      if (response?.isSuccess) {
        setNotifications([])
      }
    } catch {
      // silently ignore
    } finally {
      setShowDeleteConfirm(false)
    }
  }

  const handleLoadMore = () => {
    if (!loading && hasMore) {
      fetchNotifications(pageIndex + 1, true)
    }
  }

  const unseenCount = notifications.filter(n => !n.seenDate).length

  const formatTime = (dateStr) => {
    if (!dateStr) return ''
    const date = new Date(dateStr)
    const now = new Date()
    const diffMs = now - date
    const diffMin = Math.floor(diffMs / 60000)
    if (diffMin < 1) return t('common:time.justNow')
    if (diffMin < 60) return t('common:time.minutesAgo', { count: diffMin })
    const diffH = Math.floor(diffMin / 60)
    if (diffH < 24) return t('common:time.hoursAgo', { count: diffH })
    const diffD = Math.floor(diffH / 24)
    if (diffD < 7) return t('common:time.daysAgo', { count: diffD })
    return formatDateIntl(date)
  }

  const formatFullDate = (dateStr) => {
    if (!dateStr) return ''
    return formatDateTimeIntl(dateStr, {
      year: 'numeric', month: 'short', day: 'numeric',
      hour: '2-digit', minute: '2-digit'
    }, '')
  }

  const getTypeIcon = (type) => {
    switch (type) {
      case 0: return 'info'
      case 1: return 'warning'
      case 2: return 'error'
      case 3: return 'check_circle'
      default: return 'notifications'
    }
  }

  const getTypeClass = (type) => {
    switch (type) {
      case 0: return 'info'
      case 1: return 'warning'
      case 2: return 'error'
      case 3: return 'success'
      default: return 'info'
    }
  }

  return (
    <>
      <div
        className={`notification-backdrop ${isOpen ? 'visible' : ''}`}
        onClick={onClose}
        aria-hidden="true"
      />
      <div
        ref={panelRef}
        className={`notification-panel ${isOpen ? 'open' : ''}`}
      >
        <div className="notification-panel-header">
          <h3>{t('notifications.title')}</h3>
          <div className="notification-header-actions">
            {unseenCount > 0 && (
              <button
                className="notification-header-btn"
                onClick={handleMarkAllSeen}
                data-tour="notifications.mark-all-read"
                title={t('notifications.markAllRead')}
              >
                <Icon name="done_all" size={18} />
              </button>
            )}
            {notifications.length > 0 && (
              <button
                className="notification-header-btn danger"
                onClick={() => setShowDeleteConfirm(true)}
                data-tour="notifications.delete-all"
                title={t('notifications.deleteAll')}
              >
                <Icon name="delete_sweep" size={18} />
              </button>
            )}
            <button
              className="notification-header-btn"
              onClick={onClose}
              title={t('common:actions.close')}
            >
              <Icon name="close" size={18} />
            </button>
          </div>
        </div>

        {showDeleteConfirm && (
          <div className="notification-confirm">
            <Icon name="warning" size={20} />
            <span>{t('notifications.deleteAllConfirm')}</span>
            <div className="notification-confirm-actions">
              <button className="confirm-btn cancel" onClick={() => setShowDeleteConfirm(false)}>{t('common:actions.cancel')}</button>
              <button className="confirm-btn delete" data-tour="notifications.delete-all-confirm" onClick={handleDeleteAll}>{t('notifications.deleteAllButton')}</button>
            </div>
          </div>
        )}

        <div className="notification-panel-body">
          {loading && notifications.length === 0 ? (
            <div className="notification-empty">
              <Icon name="hourglass_empty" size={40} />
              <p>{t('common:state.loading')}</p>
            </div>
          ) : notifications.length === 0 ? (
            <div className="notification-empty">
              <Icon name="notifications_none" size={40} />
              <p>{t('notifications.empty')}</p>
            </div>
          ) : (
            <>
              {notifications.map(n => { const link = safeLink(n.actionLink); return (
                <div
                  key={n.id}
                  className={`notification-item ${!n.seenDate ? 'unseen' : ''} ${link ? 'clickable' : ''}`}
                  onClick={() => {
                    if (link) window.open(link, '_blank', 'noopener,noreferrer')
                  }}
                >
                  <div className={`notification-icon ${getTypeClass(n.type)}`}>
                    <Icon name={getTypeIcon(n.type)} size={20} />
                  </div>
                  <div className="notification-content">
                    <p className="notification-text">
                      {n.text || n.typeDescription || t('notifications.fallback')}
                    </p>
                    <span className="notification-time" title={formatFullDate(n.creationDate)}>
                      {formatTime(n.creationDate)} · {formatFullDate(n.creationDate)}
                    </span>
                  </div>
                  <div className="notification-actions">
                    {link && (
                      <button
                        className="notification-action-btn"
                        onClick={(e) => { e.stopPropagation(); window.open(link, '_blank', 'noopener,noreferrer') }}
                        title={t('notifications.openLink')}
                      >
                        <Icon name="open_in_new" size={16} />
                      </button>
                    )}
                    {!n.seenDate && (
                      <button
                        className="notification-action-btn"
                        onClick={(e) => { e.stopPropagation(); handleMarkSeen(n.id) }}
                        title={t('notifications.markRead')}
                      >
                        <Icon name="check" size={16} />
                      </button>
                    )}
                    <button
                      className="notification-action-btn danger"
                      onClick={(e) => { e.stopPropagation(); handleDelete(n.id) }}
                      title={t('common:actions.delete')}
                    >
                      <Icon name="close" size={16} />
                    </button>
                  </div>
                </div>
              ) })}
              {hasMore && (
                <button
                  className="notification-load-more"
                  onClick={handleLoadMore}
                  disabled={loading}
                >
                  {loading ? t('common:state.loading') : t('notifications.loadMore')}
                </button>
              )}
            </>
          )}
        </div>
      </div>
    </>
  )
}

export default NotificationPanel
