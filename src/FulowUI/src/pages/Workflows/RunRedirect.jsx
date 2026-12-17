import { useEffect, useState } from 'react'
import { Navigate, useParams } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import workflowService from '../../services/workflowService'
import { SkeletonDetail } from '../../components/Skeleton'

/**
 * Opens a run known only by its id, such as the parent of a run, whose page also needs the id of
 * its workflow.
 */
export default function RunRedirect() {
  const { t } = useTranslation('workflows')
  const { runId } = useParams()
  const [target, setTarget] = useState(undefined)

  useEffect(() => {
    let active = true

    workflowService.getRunDetail(runId)
      .then(r => { if (active) setTarget(r?.data?.workflowId ? `/workflows/${r.data.workflowId}/runs/${runId}` : null) })
      .catch(() => { if (active) setTarget(null) })

    return () => { active = false }
  }, [runId])

  if (target === undefined) return <SkeletonDetail />
  if (target === null) return <div className="wfr-loading">{t('run.notFound')}</div>

  return <Navigate to={target} replace />
}
