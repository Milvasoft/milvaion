import { useCallback, useEffect, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import appService from '../../services/appService'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import Modal from '../../components/Modal'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import TableActions, { ActionButton } from '../../components/TableActions'
import { TableFooter } from '../../components/TableParts'
import { ListHeader, ListToolbar, ListSearch } from '../../components/ListPage'
import useDataChanged from '../../hooks/useDataChanged'
// Shared list-page styling (header, table, form panel) lives in RoleList.css, scoped under .role-list.
import '../UserManagement/RoleList.css'

/** The apps of the project: pages of components that run workflows and show what they made. */
export default function AppList() {
  const { t } = useTranslation('apps')
  const navigate = useNavigate()
  const [apps, setApps] = useState([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const [search, setSearch] = useState('')
  const [debounced, setDebounced] = useState('')
  const [creating, setCreating] = useState(false)
  const [form, setForm] = useState({ name: '', description: '' })
  const [formError, setFormError] = useState('')
  const [saving, setSaving] = useState(false)
  const { modalProps, showConfirm, showSuccess, showError } = useModal()

  useEffect(() => {
    const timer = setTimeout(() => setDebounced(search), 400)

    return () => clearTimeout(timer)
  }, [search])

  const load = useCallback(async ({ silent = false } = {}) => {
    try {
      if (!silent) setLoading(true)
      setError(null)

      const response = await appService.getAll(debounced ? { searchTerm: debounced } : {})

      setApps(response?.data?.data || response?.data || [])
    } catch (err) {
      setError(getApiErrorMessage(err, t('errors.loadList')))
    } finally {
      setLoading(false)
    }
  }, [debounced, t])

  useDataChanged(() => load({ silent: true }))

  useEffect(() => {
    load()
  }, [load])

  const openCreate = () => {
    setForm({ name: '', description: '' })
    setFormError('')
    setCreating(true)
  }

  const create = async (event) => {
    event.preventDefault()

    if (!form.name.trim()) return setFormError(t('form.nameRequired'))

    setSaving(true)
    setFormError('')

    try {
      const response = await appService.create({
        name: form.name.trim(),
        description: form.description.trim() || null,
        definition: { components: [] },
        access: 'Public',
        roles: [],
        allowedOrigins: [],
        isPublished: false,
      })
      const created = response?.data || response

      reportToTour('app created')
      setCreating(false)
      navigate(`/apps/${created.id}`, { state: { address: created.path } })
    } catch (err) {
      setFormError(getApiErrorMessage(err, t('errors.save')))
    } finally {
      setSaving(false)
    }
  }

  const remove = async (app) => {
    const confirmed = await showConfirm(t('delete.message', { name: app.name }), t('delete.title'), t('common:actions.delete'), t('common:actions.cancel'))

    if (!confirmed) return

    try {
      await appService.delete(app.id)
      reportToTour('app deleted')
      await load()
      await showSuccess(t('toast.deleted'))
    } catch (err) {
      await showError(getApiErrorMessage(err, t('errors.delete')))
    }
  }

  return (
    <div className="page role-list app-list">
      <ListHeader
        icon="dashboard_customize"
        title={t('list.title')}
        meta={<span>{t('list.total', { count: apps.length })}</span>}
        actions={
          <button type="button" className="dtl-btn dtl-btn--primary" data-tour="apps.new" onClick={openCreate}>
            <Icon name="add" size={18} />
            {t('list.create')}
          </button>
        }
      />

      <Modal {...modalProps} />

      {!(apps.length === 0 && !search) && (
        <ListToolbar>
          <ListSearch value={search} onChange={setSearch} placeholder={t('list.search')} />
        </ListToolbar>
      )}

      {loading ? (
        <SkeletonTable rows={6} columns={4} />
      ) : error ? (
        <div className="error">{error}</div>
      ) : apps.length === 0 && !search ? (
        <div className="empty-state-card">
          <div className="empty-icon"><Icon name="dashboard_customize" size={64} /></div>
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
                  <th>{t('list.columns.app')}</th>
                  <th>{t('list.columns.components')}</th>
                  <th>{t('list.columns.access')}</th>
                  <th>{t('list.columns.state')}</th>
                  <th className="mv-table-actions">{t('common:fields.actions')}</th>
                </tr>
              </thead>
              <tbody>
                {apps.map(app => (
                  <tr key={app.id} className="mv-table-row is-clickable" onClick={() => navigate(`/apps/${app.id}`)}>
                    <td>
                      <span className="mv-table-primary">{app.name}</span>
                      {app.description && <span className="mv-table-muted">{app.description}</span>}
                    </td>
                    <td>{app.componentCount}</td>
                    <td>{t(`access.${app.access}`)}</td>
                    <td>
                      <span className={'dtl-badge ' + (app.isPublished ? 'dtl-badge--success' : 'dtl-badge--muted')}>
                        {app.isPublished ? t('list.published') : t('list.draft')}
                      </span>
                    </td>
                    <td className="mv-table-actions">
                      <TableActions>
                        <ActionButton intent="edit" icon="edit" data-tour="apps.edit" title={t('common:actions.edit')} onClick={() => navigate(`/apps/${app.id}`)} />
                        <ActionButton intent="danger" icon="delete" data-tour="apps.delete" title={t('common:actions.delete')} onClick={() => remove(app)} />
                      </TableActions>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>

          <TableFooter totalCount={apps.length} noun={t('list.footerNoun')} />
        </div>
      )}

      {creating && (
        <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) setCreating(false) }}>
          <div className="form-modal" role="dialog" aria-modal="true" aria-label={t('form.createTitle')}>
            <form onSubmit={create} data-tour-scope="apps.form">
              <div className="form-modal-header">
                <h2>{t('form.createTitle')}</h2>
                <button type="button" className="modal-close-btn" onClick={() => setCreating(false)} aria-label={t('common:actions.close')}>
                  <Icon name="close" size={20} />
                </button>
              </div>

              <div className="form-modal-body">
                {formError && <div className="form-error" role="alert"><Icon name="error" size={16} /><span>{formError}</span></div>}

                <div className="form-group">
                  <label htmlFor="appName">{t('form.name')}</label>
                  <input id="appName" type="text" className="form-input" maxLength={100} value={form.name} autoFocus
                    onChange={(e) => setForm(prev => ({ ...prev, name: e.target.value }))} placeholder={t('form.namePlaceholder')} />
                </div>

                <div className="form-group">
                  <label htmlFor="appDescription"><InfoTip text={t('form.descriptionHint')} />{t('common:fields.description')}</label>
                  <textarea id="appDescription" className="form-input" rows={3} maxLength={1000} value={form.description}
                    onChange={(e) => setForm(prev => ({ ...prev, description: e.target.value }))} />
                </div>
              </div>

              <div className="form-modal-footer">
                <button type="button" className="btn-cancel" onClick={() => setCreating(false)}>{t('common:actions.cancel')}</button>
                <button type="submit" className="btn-submit" data-tour="apps.create" disabled={saving}>{saving ? t('common:state.saving') : t('form.create')}</button>
              </div>
            </form>
          </div>
        </div>
      )}
    </div>
  )
}
