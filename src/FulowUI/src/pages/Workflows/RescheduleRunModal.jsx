import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'
import { reportToTour } from '../../utils/tour'
import DateTimePicker from '../../components/DateTimePicker'
import workflowService from '../../services/workflowService'
import { toLocalDateTimeInput, localDateTimeInputToIso } from '../../utils/dateUtils'
import '../../components/TriggerWorkflowModal.css'
import ModalPortal from '../../components/ModalPortal'

/**
 * Moves a run that has not started yet to another time.
 *
 * @param {{id: string, scheduledAt: string}} run
 * @param {() => void} onClose
 * @param {() => void} onRescheduled
 */
function RescheduleRunModal({ run, onClose, onRescheduled }) {
  const { t } = useTranslation('workflows')
  const [executeAt, setExecuteAt] = useState(() => toLocalDateTimeInput(run.scheduledAt))
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState(null)

  const iso = localDateTimeInputToIso(executeAt)

  const handleSave = async () => {
    if (new Date(iso) <= new Date()) {
      setError(t('reschedule.pastTime'))
      return
    }

    setSaving(true)
    setError(null)

    try {
      await workflowService.rescheduleRun(run.id, iso)
    } catch (err) {
      console.error('Reschedule failed:', err)
      setError(err.isValidationError ? err.message : t('reschedule.failed'))
      setSaving(false)
      return
    }

    reportToTour('workflow run rescheduled')
    onRescheduled()
  }

  return (
    <ModalPortal>
    <div className="modal-overlay" onClick={() => !saving && onClose()}>
      <div className="modal-content wfr-reschedule" role="dialog" aria-modal="true" aria-label={t('reschedule.title')} onClick={e => e.stopPropagation()}>
        <div className="modal-header">
          <h2><Icon name="schedule" size={22} /> {t('reschedule.title')}</h2>
          <button className="modal-close-btn" onClick={onClose} disabled={saving} aria-label={t('common:actions.close')}>
            <Icon name="close" size={20} />
          </button>
        </div>

        <div className="modal-body twm-body">
          <div className="twm-field">
            <label className="twm-label" htmlFor="reschedule-at">{t('reschedule.runAt')}</label>
            <DateTimePicker
              id="reschedule-at"
              value={executeAt}
              onChange={e => { setExecuteAt(e.target.value); setError(null) }}
              min={toLocalDateTimeInput(new Date())}
              clearable={false}
              disabled={saving}
            />
            <span className="twm-hint twm-hint--below">{t('reschedule.localTime', { zone: Intl.DateTimeFormat().resolvedOptions().timeZone })}</span>
            {error && <span className="twm-error" role="alert">{error}</span>}
          </div>
        </div>

        <div className="modal-footer">
          <button className="dtl-btn dtl-btn--secondary" onClick={onClose} disabled={saving}>{t('common:actions.cancel')}</button>
          <button className="dtl-btn dtl-btn--primary" data-tour="runs.reschedule-save" onClick={handleSave} disabled={saving || !iso}>
            <Icon name={saving ? 'hourglass_empty' : 'schedule'} size={16} /> {saving ? t('reschedule.saving') : t('reschedule.action')}
          </button>
        </div>
      </div>
    </div>
    </ModalPortal>
  )
}

export default RescheduleRunModal
