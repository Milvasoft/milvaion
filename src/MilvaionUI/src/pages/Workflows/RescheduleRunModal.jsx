import { useState } from 'react'
import Icon from '../../components/Icon'
import DateTimePicker from '../../components/DateTimePicker'
import workflowService from '../../services/workflowService'
import { toLocalDateTimeInput, localDateTimeInputToIso } from '../../utils/dateUtils'
import '../../components/TriggerWorkflowModal.css'

/**
 * Moves a run that has not started yet to another time.
 *
 * @param {{id: string, scheduledAt: string}} run
 * @param {() => void} onClose
 * @param {() => void} onRescheduled
 */
function RescheduleRunModal({ run, onClose, onRescheduled }) {
  const [executeAt, setExecuteAt] = useState(() => toLocalDateTimeInput(run.scheduledAt))
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState(null)

  const iso = localDateTimeInputToIso(executeAt)

  const handleSave = async () => {
    if (new Date(iso) <= new Date()) {
      setError('Pick a time in the future.')
      return
    }

    setSaving(true)
    setError(null)

    try {
      await workflowService.rescheduleRun(run.id, iso)
    } catch (err) {
      console.error('Reschedule failed:', err)
      setError(err.isValidationError ? err.message : 'Failed to reschedule the run.')
      setSaving(false)
      return
    }

    onRescheduled()
  }

  return (
    <div className="modal-overlay" onClick={() => !saving && onClose()}>
      <div className="modal-content" onClick={e => e.stopPropagation()}>
        <div className="modal-header">
          <h2><Icon name="schedule" size={22} /> Reschedule Run</h2>
          <button className="modal-close-btn" onClick={onClose} disabled={saving}>
            <Icon name="close" size={20} />
          </button>
        </div>

        <div className="modal-body twm-body">
          <div className="twm-field">
            <label className="twm-label" htmlFor="reschedule-at">Run At</label>
            <DateTimePicker
              id="reschedule-at"
              value={executeAt}
              onChange={e => { setExecuteAt(e.target.value); setError(null) }}
              min={toLocalDateTimeInput(new Date())}
              clearable={false}
              disabled={saving}
            />
            <span className="twm-hint twm-hint--below">Your local time ({Intl.DateTimeFormat().resolvedOptions().timeZone}).</span>
            {error && <span className="twm-error">{error}</span>}
          </div>
        </div>

        <div className="modal-footer">
          <button className="dtl-btn dtl-btn--secondary" onClick={onClose} disabled={saving}>Cancel</button>
          <button className="dtl-btn dtl-btn--primary" onClick={handleSave} disabled={saving || !iso}>
            <Icon name={saving ? 'hourglass_empty' : 'schedule'} size={16} /> {saving ? 'Rescheduling…' : 'Reschedule'}
          </button>
        </div>
      </div>
    </div>
  )
}

export default RescheduleRunModal
