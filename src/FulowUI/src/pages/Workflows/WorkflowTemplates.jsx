import { useCallback, useEffect, useMemo, useState } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import workflowService from '../../services/workflowService'
import workerService from '../../services/workerService'
import { connectorService } from '../../services/connectorService'
import { aiConnectionService } from '../../services/aiConnectionService'
import Icon from '../../components/Icon'
import ServiceLogo, { hasServiceLogo } from '../../components/ServiceLogo'
import { ListHeader, ListSearch, ListToolbar } from '../../components/ListPage'
import { SkeletonGrid } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { groupTemplates, workflowOf } from './workflowTemplates'
import './WorkflowTemplates.css'

/** What the project has to fill a template with. Somebody who may not read a list gets the template's own values. */
async function readProject() {
  const read = async (request) => {
    try {
      return (await request)?.data ?? []
    } catch {
      return []
    }
  }

  const [workers, connections, aiConnections] = await Promise.all([
    read(workerService.getAll()), read(connectorService.getConnections()), read(aiConnectionService.getAll()),
  ])

  return { workers, connections, aiConnections }
}

/** The template gallery: pick a workflow to start from. It is created paused and opens in the builder. */
function WorkflowTemplates() {
  const { t } = useTranslation('templates')
  const navigate = useNavigate()
  const [templates, setTemplates] = useState(null)
  const [search, setSearch] = useState('')
  const [creating, setCreating] = useState(null)
  const [error, setError] = useState('')

  const load = useCallback(async () => {
    setError('')

    try {
      setTemplates((await workflowService.getTemplates())?.data ?? [])
    } catch (err) {
      setError(getApiErrorMessage(err, t('errors.load')))
      setTemplates([])
    }
  }, [t])

  useEffect(() => { load() }, [load])

  const groups = useMemo(() => groupTemplates((templates ?? []).map(template => ({
    ...template,
    name: t(`items.${template.id}.name`, { defaultValue: template.workflow.name }),
    description: t(`items.${template.id}.description`, { defaultValue: template.workflow.description }),
  })), search), [templates, search, t])

  const use = async (template) => {
    setCreating(template.id)
    setError('')

    try {
      const response = await workflowService.create(workflowOf(template, { ...await readProject(), name: template.name, description: template.description }))

      if (!response?.isSuccess || !response.data) {
        setError(response?.messages?.map(m => m.message).filter(Boolean).join(' ') || t('errors.create'))
        return
      }

      // The workflow is there either way; a trigger that could not be made is added on its Triggers tab.
      if (template.trigger) await workflowService.createTrigger({ ...template.trigger, workflowId: response.data }).catch(() => null)

      reportToTour('workflow created from a template')
      navigate(`/workflows/${response.data}/builder`)
    } catch (err) {
      setError(getApiErrorMessage(err, t('errors.create')))
    } finally {
      setCreating(null)
    }
  }

  return (
    <div className="page wt-page">
      <ListHeader
        icon="dashboard_customize"
        title={t('title')}
        meta={<span>{t('subtitle')}</span>}
        actions={<Link to="/workflows" className="dtl-btn"><Icon name="arrow_back" size={18} />{t('back')}</Link>}
      />
      <ListToolbar><ListSearch value={search} onChange={setSearch} placeholder={t('search')} /></ListToolbar>

      {error && <div className="wt-error" role="alert">{error}</div>}
      {templates === null && <SkeletonGrid cards={6} lines={3} />}
      {templates !== null && !error && groups.length === 0 && <p className="wt-empty">{t('empty')}</p>}

      {groups.map(({ category, items }) => (
        <section key={category} className="wt-group">
          <h2>{t(`categories.${category}`, { defaultValue: category })}</h2>
          <div className="wt-grid">
            {items.map(template => (
              <article key={template.id} className="wt-card">
                <div className="wt-card-h">
                  <span className="wt-ico"><Icon name={template.icon || 'account_tree'} size={20} /></span>
                  <h3>{template.name}</h3>
                </div>
                <p>{template.description}</p>
                <div className="wt-card-f">
                  <ul className="wt-needs" aria-label={t('needs')}>
                    {template.needs.map(need => (
                      <li key={need}>
                        {hasServiceLogo(need) && <ServiceLogo service={need} size={14} />}
                        {t(`need.${need}`, { defaultValue: need })}
                      </li>
                    ))}
                  </ul>
                  <button
                    type="button"
                    className="dtl-btn dtl-btn--primary"
                    data-tour="templates.use"
                    aria-label={t('useNamed', { name: template.name })}
                    disabled={creating !== null}
                    onClick={() => use(template)}
                  >
                    {creating === template.id ? t('creating') : t('use')}
                  </button>
                </div>
              </article>
            ))}
          </div>
        </section>
      ))}
    </div>
  )
}

export default WorkflowTemplates
