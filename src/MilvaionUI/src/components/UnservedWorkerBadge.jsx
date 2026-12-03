import PropTypes from 'prop-types'
import Icon from './Icon'
import { unservedMessage } from '../utils/workerCoverage'
import './UnservedWorkerBadge.css'

/** A small warning that no worker of the project serves a job's worker. */
export function UnservedWorkerBadge({ item }) {
  if (!item) return null

  return (
    <span className="unserved-worker-badge" title={unservedMessage(item)} role="note" aria-label={unservedMessage(item)}>
      <Icon name="link_off" size={14} />
      No worker
    </span>
  )
}

UnservedWorkerBadge.propTypes = { item: PropTypes.object }

/** The same as a banner, for the job detail page. */
export function UnservedWorkerBanner({ item }) {
  if (!item) return null

  return (
    <div className="unserved-worker-banner" role="alert">
      <Icon name="link_off" size={20} />
      <span>{unservedMessage(item)}</span>
    </div>
  )
}

UnservedWorkerBanner.propTypes = { item: PropTypes.object }
