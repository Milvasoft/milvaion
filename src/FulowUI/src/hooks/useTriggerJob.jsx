import { useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import jobService from '../services/jobService'
import { useModal } from './useModal'
import { triggerResultModal } from '../components/TriggerResult'

/**
 * Custom hook for triggering jobs with modal feedback and force retry support.
 * Handles success/error states and concurrent policy violations.
 * 
 * @returns {Object} { triggerJob, triggering, modalProps }
 */
export function useTriggerJob() {
  const [triggering, setTriggering] = useState(false)
  const { modalProps, showModal } = useModal()
  const navigate = useNavigate()
  const { t } = useTranslation('shared')

  /**
   * Triggers a job with optional force parameter and custom job data.
   * Shows success/error modals and handles concurrent policy violations.
   * 
   * @param {string} jobId - Job ID to trigger
   * @param {string} reason - Reason for triggering (default: 'Manual trigger by user')
   * @param {boolean} force - Force trigger bypassing concurrent policy (default: false)
   * @param {string|null} jobData - Optional custom job data JSON (default: null, uses job's existing data)
   * @param {Function} onSuccess - Optional callback on success (receives correlationId)
   * @returns {Promise<boolean>} True if successful, false otherwise
   */
  const triggerJob = async (jobId, reason = 'Manual trigger by user', force = false, jobData = null, onSuccess = null) => {
    if (triggering) return false

    setTriggering(true)

    try {
      const response = await jobService.trigger(jobId, reason, force, jobData)

      if (response.success || response.isSuccess) {
        /*
         * The trigger command returns `Response<Guid>` and that Guid is the occurrence id -
         * the backend even creates it as `occurrenceId` and copies it into `CorrelationId`
         * because for a manual trigger the two are the same value.
         *
         * This read `response.data.id`, which is a property of an object that is not there:
         * `data` is the Guid itself. So the dialog has been showing an empty box, and the
         * `onSuccess` callback has been handing `undefined` to its callers. Both shapes are
         * accepted now so it keeps working if the payload is ever wrapped.
         */
        const occurrenceId = typeof response.data === 'string' ? response.data : response.data?.id

        showModal(triggerResultModal({
          title: force ? t('trigger.forceSucceeded') : t('trigger.succeeded'),
          // Named for what it is. It was labelled "Correlation ID" - the same value here,
          // but that name sends people looking for a different kind of record.
          label: t('trigger.occurrenceId'),
          id: occurrenceId,
          goToLabel: t('trigger.goToOccurrence'),
          to: `/occurrences/${occurrenceId}`,
          navigate,
          notes: [
            jobData && { text: t('trigger.customData'), tone: 'info' },
            force && { text: t('trigger.bypassed'), tone: 'warning' },
          ],
          onConfirm: () => {
            if (onSuccess) onSuccess(occurrenceId)
          }
        }))

        return true
      } else {
        const errorMessage = response.message ||
          response.messages?.[0]?.message ||
          t('trigger.failed')

        // Check if it's a concurrent policy violation
        if (errorMessage.includes('ConcurrentExecutionPolicy') ||
          errorMessage.includes('MaxConcurrent') ||
          errorMessage.includes('already has')) {

          // Show force trigger confirmation modal
          showModal({
            title: t('trigger.policyTitle'),
            message: (
              <div style={{ textAlign: 'left' }}>
                <p>{errorMessage}</p>
                <br />
                <p><strong>{t('trigger.forceQuestion')}</strong></p>
                <p style={{ fontSize: '14px', color: 'var(--text-muted)' }}>
                  {t('trigger.forceExplanation')}
                </p>
              </div>
            ),
            confirmText: t('trigger.force'),
            cancelText: t('common:actions.cancel'),
            showCancel: true,
            onConfirm: () => triggerJob(jobId, reason, true, jobData, onSuccess)
          })
        } else {
          // Show regular error modal
          showModal({
            title: t('trigger.failedTitle'),
            message: errorMessage,
            confirmText: t('modal.ok')
          })
        }

        return false
      }
    } catch (err) {
      console.error('Trigger error:', err)

      const errorMessage = err.response?.data?.message ||
        err.response?.data?.messages?.[0]?.message ||
        err.message ||
        t('trigger.failed')

      // Check if it's a concurrent policy error
      if (errorMessage.includes('ConcurrentExecutionPolicy') ||
        errorMessage.includes('MaxConcurrent') ||
        errorMessage.includes('already has')) {

        showModal({
          title: t('trigger.policyTitle'),
          message: (
            <div style={{ textAlign: 'left' }}>
              <p>{errorMessage}</p>
              <br />
              <p><strong>{t('trigger.forceQuestion')}</strong></p>
              <p style={{ fontSize: '14px', color: 'var(--text-muted)' }}>
                {t('trigger.forceExplanation')}
              </p>
            </div>
          ),
          confirmText: t('trigger.force'),
          cancelText: t('common:actions.cancel'),
          showCancel: true,
          onConfirm: () => triggerJob(jobId, reason, true, jobData, onSuccess)
        })
      } else {
        showModal({
          title: t('trigger.failedTitle'),
          message: errorMessage,
          confirmText: t('modal.ok')
        })
      }

      return false
    } finally {
      setTriggering(false)
    }
  }

  return {
    triggerJob,
    triggering,
    modalProps
  }
}
