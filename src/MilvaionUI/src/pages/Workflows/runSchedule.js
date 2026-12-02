import { parseApiInstant } from '../../utils/dateUtils'

/** Is this run waiting for a start time that has not come yet? Only such a run can be moved. */
export function isScheduledForLater(run) {
  return run.status === 0 && !!run.scheduledAt && parseApiInstant(run.scheduledAt) > new Date()
}
