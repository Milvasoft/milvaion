import { useState, useEffect, useCallback } from 'react'
import { Link } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import calendarService from '../../services/calendarService'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import DateTimePicker from '../../components/DateTimePicker'
import Modal from '../../components/Modal'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import AuditInfoCard from '../../components/AuditInfoCard'
import TableActions, { ActionButton } from '../../components/TableActions'
import { TableFooter } from '../../components/TableParts'
import { ListHeader, ListToolbar, ListSearch } from '../../components/ListPage'
import { WEEKDAYS, weekdayShortName } from '../../utils/timeZones'
import { t as translate } from '../../i18n'
import useDataChanged from '../../hooks/useDataChanged'
// Shared list-page styling (header, table, form modal) lives in RoleList.css, scoped under .role-list.
import '../UserManagement/RoleList.css'
import './CalendarList.css'

const emptyForm = () => ({ name: '', description: '', dates: [], dateRanges: [], weekdays: [] })

const summarize = (calendar) => {
  const parts = []
  if (calendar.weekdays?.length) parts.push(calendar.weekdays.map(d => weekdayShortName(d)).join(translate('calendars:list.weekdaySeparator')))
  if (calendar.dateCount) parts.push(translate('calendars:list.dates', { count: calendar.dateCount }))
  if (calendar.dateRangeCount) parts.push(translate('calendars:list.ranges', { count: calendar.dateRangeCount }))
  return parts.join(' · ') || '—'
}

function CalendarList() {
  const { t } = useTranslation('calendars')
  const [calendars, setCalendars] = useState([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const [searchTerm, setSearchTerm] = useState('')
  const [debouncedSearchTerm, setDebouncedSearchTerm] = useState('')

  const [showFormModal, setShowFormModal] = useState(false)
  const [editing, setEditing] = useState(null)
  const [formData, setFormData] = useState(emptyForm())
  const [newDate, setNewDate] = useState('')
  const [newRange, setNewRange] = useState({ start: '', end: '', label: '' })
  const [formLoading, setFormLoading] = useState(false)
  const [formError, setFormError] = useState('')

  const { modalProps, showConfirm, showSuccess, showError } = useModal()

  useEffect(() => {
    const timer = setTimeout(() => setDebouncedSearchTerm(searchTerm), 400)
    return () => clearTimeout(timer)
  }, [searchTerm])

  const loadCalendars = useCallback(async (showLoading = false) => {
    try {
      if (showLoading) setLoading(true)
      setError(null)

      const response = await calendarService.getAll(debouncedSearchTerm ? { searchTerm: debouncedSearchTerm } : {})
      setCalendars(response?.data?.data || response?.data || [])
    } catch (err) {
      setError(getApiErrorMessage(err, translate('calendars:errors.loadList')))
    } finally {
      if (showLoading) setLoading(false)
    }
  }, [debouncedSearchTerm])

  useDataChanged(() => loadCalendars())

  useEffect(() => {
    loadCalendars(true)
  }, [loadCalendars])

  const openCreate = () => {
    setEditing(null)
    setFormData(emptyForm())
    setNewDate('')
    setNewRange({ start: '', end: '', label: '' })
    setFormError('')
    setShowFormModal(true)
  }

  const openEdit = async (calendar) => {
    setFormError('')
    setNewDate('')
    setNewRange({ start: '', end: '', label: '' })

    try {
      const response = await calendarService.getById(calendar.id)
      const detail = response?.data || response

      setEditing(detail)
      setFormData({
        name: detail.name || '',
        description: detail.description || '',
        dates: detail.dates || [],
        dateRanges: (detail.dateRanges || []).map(r => ({ start: r.start, end: r.end, label: r.label || '' })),
        weekdays: detail.weekdays || []
      })
      setShowFormModal(true)
    } catch (err) {
      await showError(getApiErrorMessage(err, t('errors.load')))
    }
  }

  const handleDelete = async (calendar) => {
    const confirmed = await showConfirm(
      t('delete.message', { name: calendar.name }),
      t('delete.title'),
      t('common:actions.delete'),
      t('common:actions.cancel')
    )
    if (!confirmed) return

    try {
      const response = await calendarService.delete(calendar.id)
      if (response?.isSuccess === false) {
        await showError(response.messages?.[0]?.message || t('errors.delete'))
        return
      }
      reportToTour('calendar deleted')
      await loadCalendars(true)
      await showSuccess(t('toast.deleted'))
    } catch (err) {
      await showError(getApiErrorMessage(err, t('errors.delete')))
    }
  }

  const toggleWeekday = (day) => {
    setFormData(prev => ({
      ...prev,
      weekdays: prev.weekdays.includes(day) ? prev.weekdays.filter(d => d !== day) : [...prev.weekdays, day].sort()
    }))
  }

  const addDate = () => {
    if (!newDate || formData.dates.includes(newDate)) return
    setFormData(prev => ({ ...prev, dates: [...prev.dates, newDate].sort() }))
    setNewDate('')
  }

  const addRange = () => {
    if (!newRange.start || !newRange.end) {
      setFormError(t('form.errors.rangeIncomplete'))
      return
    }
    if (newRange.end < newRange.start) {
      setFormError(t('form.errors.rangeOrder'))
      return
    }
    setFormError('')
    setFormData(prev => ({ ...prev, dateRanges: [...prev.dateRanges, { ...newRange }].sort((a, b) => a.start.localeCompare(b.start)) }))
    setNewRange({ start: '', end: '', label: '' })
  }

  const handleSubmit = async () => {
    if (!formData.name.trim()) {
      setFormError(t('form.errors.nameRequired'))
      return
    }

    if (formData.dates.length + formData.dateRanges.length + formData.weekdays.length === 0) {
      setFormError(t('form.errors.empty'))
      return
    }

    setFormLoading(true)
    setFormError('')

    const payload = {
      name: formData.name.trim(),
      description: formData.description,
      dates: formData.dates,
      dateRanges: formData.dateRanges.map(r => ({ start: r.start, end: r.end, label: r.label || null })),
      weekdays: formData.weekdays
    }

    try {
      const response = editing ? await calendarService.update(editing.id, payload) : await calendarService.create(payload)

      if (response?.isSuccess === false) {
        setFormError(response.messages?.map(m => m.message).join(' ') || t('errors.save'))
        return
      }

      reportToTour('calendar saved')
      setShowFormModal(false)
      loadCalendars(true)
      await showSuccess(editing ? t('toast.updated') : t('toast.created'))
    } catch (err) {
      setFormError(getApiErrorMessage(err, t('errors.save')))
    } finally {
      setFormLoading(false)
    }
  }

  const header = (
    <ListHeader
      icon="event_busy"
      title={t('list.title')}
      meta={<span>{t('list.total', { count: calendars.length })}</span>}
      actions={
        <button type="button" className="dtl-btn dtl-btn--primary" onClick={openCreate} data-tour="calendars.new">
          <Icon name="add" size={18} />
          {t('list.create')}
        </button>
      }
    />
  )

  return (
    <div className="page role-list calendar-list">
      {header}

      <Modal {...modalProps} />

      {!(calendars.length === 0 && !searchTerm) && (
        <ListToolbar>
          <ListSearch value={searchTerm} onChange={setSearchTerm} placeholder={t('list.search')} />
        </ListToolbar>
      )}

      {/* Only the list waits on a load; the search box stays, so typing is not interrupted. */}
      {loading ? (
        <SkeletonTable rows={8} columns={4} />
      ) : error ? (
        <div className="error">{error}</div>
      ) : calendars.length === 0 && !searchTerm ? (
        <div className="empty-state-card">
          <div className="empty-icon">
            <Icon name="event_busy" size={64} />
          </div>
          <h3>{t('list.emptyTitle')}</h3>
          <p>{t('list.emptyText')}</p>
          <button className="empty-action-btn" onClick={openCreate}>{t('list.createFirst')}</button>
        </div>
      ) : (
        <div className="mv-table-card">
          <div className="mv-table-scroll">
            <table className="mv-table">
              <thead>
                <tr>
                  <th>{t('list.columns.calendar')}</th>
                  <th>{t('list.columns.excludes')}</th>
                  <th className="mv-table-actions">{t('common:fields.actions')}</th>
                </tr>
              </thead>
              <tbody>
                {calendars.map(calendar => (
                  <tr key={calendar.id} className="mv-table-row is-clickable" onClick={() => openEdit(calendar)}>
                    <td>
                      <span className="mv-table-primary">{calendar.name}</span>
                      {calendar.description && <span className="mv-table-muted">{calendar.description}</span>}
                    </td>
                    <td>{summarize(calendar)}</td>
                    <td className="mv-table-actions">
                      <TableActions>
                        <ActionButton intent="edit" icon="edit" title={t('common:actions.edit')} onClick={() => openEdit(calendar)} />
                        <ActionButton intent="danger" icon="delete" title={t('common:actions.delete')} onClick={() => handleDelete(calendar)} />
                      </TableActions>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>

          <TableFooter totalCount={calendars.length} noun={t('list.footerNoun')} />
        </div>
      )}

      {showFormModal && (
        <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) setShowFormModal(false) }}>
          <div className="form-modal calendar-form-modal" role="dialog" aria-modal="true" aria-label={editing ? t('form.editTitle') : t('form.createTitle')}>
            <div className="form-modal-header">
              <h2>{editing ? t('form.editTitle') : t('form.createTitle')}</h2>
              <button className="modal-close-btn" onClick={() => setShowFormModal(false)} aria-label={t('common:actions.close')}>
                <Icon name="close" size={20} />
              </button>
            </div>

            <div className="form-modal-body" data-tour-scope="calendars.form">
              {formError && <div className="form-error" role="alert"><Icon name="error" size={16} /><span>{formError}</span></div>}

              <div className="form-group">
                <label htmlFor="calendarName">{t('form.name')}</label>
                <input
                  id="calendarName"
                  type="text"
                  className="form-input"
                  value={formData.name}
                  onChange={(e) => setFormData(prev => ({ ...prev, name: e.target.value }))}
                  placeholder={t('form.namePlaceholder')}
                />
              </div>

              <div className="form-group">
                <label htmlFor="calendarDescription">{t('common:fields.description')}</label>
                <input
                  id="calendarDescription"
                  type="text"
                  className="form-input"
                  value={formData.description}
                  onChange={(e) => setFormData(prev => ({ ...prev, description: e.target.value }))}
                  placeholder={t('form.descriptionPlaceholder')}
                />
              </div>

              <div className="form-group">
                <label><InfoTip text={t('form.weekdaysHint')} />{t('form.weekdays')}</label>
                <div className="calendar-weekdays">
                  {WEEKDAYS.map((name, day) => (
                    <button
                      key={day}
                      type="button"
                      className={'calendar-weekday' + (formData.weekdays.includes(day) ? ' is-selected' : '')}
                      onClick={() => toggleWeekday(day)}
                      aria-pressed={formData.weekdays.includes(day)}
                    >
                      {weekdayShortName(day)}
                    </button>
                  ))}
                </div>
              </div>

              <div className="form-group">
                <label>{t('form.dates')}</label>
                <div className="calendar-add-row">
                  <DateTimePicker mode="date" value={newDate} onChange={(e) => setNewDate(e.target.value)} aria-label={t('form.date')} />
                  <button type="button" className="calendar-add-btn" onClick={addDate} aria-label={`${t('common:actions.add')}: ${t('form.dates')}`} data-tour="calendars.add-date" disabled={!newDate}>
                    <Icon name="add" size={16} /> {t('common:actions.add')}
                  </button>
                </div>
                {formData.dates.length > 0 && (
                  <div className="calendar-chips">
                    {formData.dates.map(date => (
                      <span key={date} className="calendar-chip">
                        {date}
                        <button type="button" onClick={() => setFormData(prev => ({ ...prev, dates: prev.dates.filter(d => d !== date) }))} aria-label={t('form.removeDate', { date })}>
                          <Icon name="close" size={14} />
                        </button>
                      </span>
                    ))}
                  </div>
                )}
              </div>

              <div className="form-group">
                <label><InfoTip text={t('form.datesHint')} />{t('form.dateRanges')}</label>
                <div className="calendar-add-row">
                  <DateTimePicker mode="date" value={newRange.start} onChange={(e) => setNewRange(prev => ({ ...prev, start: e.target.value }))} aria-label={t('form.rangeStart')} />
                  <DateTimePicker mode="date" value={newRange.end} min={newRange.start || undefined} onChange={(e) => setNewRange(prev => ({ ...prev, end: e.target.value }))} aria-label={t('form.rangeEnd')} />
                  <input type="text" className="form-input" value={newRange.label} onChange={(e) => setNewRange(prev => ({ ...prev, label: e.target.value }))} placeholder={t('form.rangeLabel')} />
                  <button type="button" className="calendar-add-btn" onClick={addRange} aria-label={`${t('common:actions.add')}: ${t('form.dateRanges')}`} data-tour="calendars.add-range">
                    <Icon name="add" size={16} /> {t('common:actions.add')}
                  </button>
                </div>
                {formData.dateRanges.length > 0 && (
                  <div className="calendar-chips">
                    {formData.dateRanges.map((range, index) => (
                      <span key={`${range.start}-${range.end}-${index}`} className="calendar-chip">
                        {range.start} → {range.end}{range.label ? ` · ${range.label}` : ''}
                        <button type="button" onClick={() => setFormData(prev => ({ ...prev, dateRanges: prev.dateRanges.filter((_, i) => i !== index) }))} aria-label={t('form.removeRange')}>
                          <Icon name="close" size={14} />
                        </button>
                      </span>
                    ))}
                  </div>
                )}
              </div>

              {editing?.jobs?.length > 0 && (
                <div className="form-group">
                  <label>{t('form.usedBy')}</label>
                  <div className="calendar-chips">
                    {editing.jobs.map(job => (
                      <Link key={job.id} to={`/jobs/${job.id}`} className="calendar-chip is-link">{job.displayName}</Link>
                    ))}
                  </div>
                </div>
              )}

              {editing?.auditInfo && <AuditInfoCard auditInfo={editing.auditInfo} inline />}
            </div>

            <div className="form-modal-footer">
              <button className="btn-cancel" onClick={() => setShowFormModal(false)}>{t('common:actions.cancel')}</button>
              <button className="btn-submit" onClick={handleSubmit} data-tour="calendars.save" disabled={formLoading}>
                {formLoading ? t('common:state.saving') : (editing ? t('form.update') : t('form.createTitle'))}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  )
}

export default CalendarList
