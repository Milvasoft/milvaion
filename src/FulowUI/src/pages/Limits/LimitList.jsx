import { useState, useEffect, useCallback } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import limitService from '../../services/limitService'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import Modal from '../../components/Modal'
import Select from '../../components/Select'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import TableActions, { ActionButton } from '../../components/TableActions'
// Shared list-page styling (header, table) lives in RoleList.css, scoped under .role-list.
import '../UserManagement/RoleList.css'
import './LimitList.css'
import { PageHeader } from '../Settings/SettingsHubParts'
import { WINDOWS, groupProblem, level, normalizeName, rateLimitProblem, share } from './limitHelpers'
import useDataChanged from '../../hooks/useDataChanged'

const REFRESH_MS = 5000

const emptyRate = () => ({ id: null, name: '', limit: '', window: 1, perKey: false, description: '' })
const emptyGroup = () => ({ id: null, name: '', maxRuns: '', description: '' })

const messageOf = (response) => response?.messages?.map(m => m.message).filter(Boolean).join(' ')

function UsageBar({ used, limit, label }) {
  const state = level(used, limit)

  return (
    <div className={`limit-usage is-${state}`} title={label}>
      <div className="limit-usage-track"><div className="limit-usage-fill" style={{ width: `${share(used, limit) * 100}%` }} /></div>
      <span className="limit-usage-text">{label}</span>
    </div>
  )
}

UsageBar.propTypes = {
  used: PropTypes.number.isRequired,
  limit: PropTypes.number.isRequired,
  label: PropTypes.string.isRequired,
}

/**
 * Rate limits and concurrency groups of the current project, with what they spend right now. Jobs and workflows name
 * them in their settings; worker code spends rate limit units with context.RateLimits.
 */
function LimitList() {
  const { t } = useTranslation('executionControl')
  const [limits, setLimits] = useState({ rateLimits: [], concurrencyLimits: [] })
  const [usage, setUsage] = useState(null)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const [expanded, setExpanded] = useState(null)

  // The edit panel: { kind: 'rate' | 'group', form }.
  const [panel, setPanel] = useState(null)
  const [saving, setSaving] = useState(false)
  const [formError, setFormError] = useState('')

  const { modalProps, showConfirm, showSuccess, showError } = useModal()

  const load = useCallback(async (showLoading = false) => {
    try {
      if (showLoading) setLoading(true)
      setError(null)

      const response = await limitService.getAll()
      setLimits(response?.data || { rateLimits: [], concurrencyLimits: [] })
    } catch (err) {
      setError(getApiErrorMessage(err, t('limits.errors.load')))
    } finally {
      if (showLoading) setLoading(false)
    }
  }, [t])

  useDataChanged(() => load())

  const loadUsage = useCallback(async () => {
    try {
      const response = await limitService.getUsage(10)
      if (response?.data) setUsage(response.data)
    } catch {
      // The live view keeps the last numbers; the next refresh tries again.
    }
  }, [])

  useEffect(() => { load(true) }, [load])

  useEffect(() => {
    loadUsage()
    const timer = setInterval(() => { if (!document.hidden) loadUsage() }, REFRESH_MS)
    return () => clearInterval(timer)
  }, [loadUsage])

  const rateUsage = (name) => usage?.rateLimits?.find(u => u.name === name)
  const groupUsage = (name) => usage?.concurrencyGroups?.find(u => u.name === name)

  const openRate = (limit = null) => {
    setFormError('')
    setPanel({ kind: 'rate', form: limit ? { ...limit, limit: String(limit.limit), description: limit.description ?? '' } : emptyRate() })
  }

  const openGroup = (group = null) => {
    setFormError('')
    setPanel({ kind: 'group', form: group ? { ...group, maxRuns: String(group.maxRuns), description: group.description ?? '' } : emptyGroup() })
  }

  const setField = (field, value) => setPanel(p => ({ ...p, form: { ...p.form, [field]: value } }))

  const closePanel = () => { if (!saving) setPanel(null) }

  const handleSave = async () => {
    const { kind, form } = panel
    const problem = kind === 'rate' ? rateLimitProblem(form) : groupProblem(form)

    if (problem) {
      setFormError(t(`limits.validation.${problem}`))
      return
    }

    setSaving(true)
    setFormError('')

    try {
      const response = kind === 'rate'
        ? await limitService.saveRateLimit({ id: form.id, name: normalizeName(form.name), limit: Number(form.limit), window: Number(form.window), perKey: form.perKey, description: form.description })
        : await limitService.saveConcurrencyGroup({ id: form.id, name: normalizeName(form.name), maxRuns: Number(form.maxRuns), description: form.description })

      if (response?.isSuccess === false) {
        setFormError(messageOf(response) || t('limits.errors.save'))
        return
      }

      reportToTour('limit saved')
      setPanel(null)
      await load()
      loadUsage()
      await showSuccess(form.id ? t('limits.toast.updated') : t('limits.toast.created'))
    } catch (err) {
      setFormError(getApiErrorMessage(err, t('limits.errors.save')))
    } finally {
      setSaving(false)
    }
  }

  const handleDelete = async (kind, item) => {
    const confirmed = await showConfirm(
      t(kind === 'rate' ? 'limits.delete.rateMessage' : 'limits.delete.groupMessage', { name: item.name }),
      t('limits.delete.title'),
      t('common:actions.delete'),
      t('common:actions.cancel')
    )
    if (!confirmed) return

    try {
      const response = kind === 'rate' ? await limitService.deleteRateLimit(item.id) : await limitService.deleteConcurrencyGroup(item.id)

      if (response?.isSuccess === false) {
        await showError(messageOf(response) || t('limits.errors.delete'))
        return
      }

      reportToTour('limit deleted')
      await load()
      await showSuccess(t('limits.toast.deleted'))
    } catch (err) {
      await showError(getApiErrorMessage(err, t('limits.errors.delete')))
    }
  }

  if (loading) return <SkeletonTable rows={6} columns={4} />
  if (error) return <div className="error">{error}</div>

  const { rateLimits, concurrencyLimits } = limits

  return (
    <div className="page role-list limit-list">
      <Modal {...modalProps} />

      <PageHeader icon="speed" title={t('limits.title')} count={rateLimits.length + concurrencyLimits.length}>
        <button className="create-btn" data-tour="limits.new" onClick={() => openRate()}>
          <Icon name="add" size={18} />
          <span>{t('limits.createRate')}</span>
        </button>
        <button className="create-btn limit-secondary-btn" data-tour="limits.new-group" onClick={() => openGroup()}>
          <Icon name="add" size={18} />
          <span>{t('limits.createGroup')}</span>
        </button>
      </PageHeader>

      {usage?.waitingRuns > 0 && (
        <div className="limit-waiting">
          <Icon name="hourglass_top" size={18} />
          <span>{t('limits.waitingRuns', { n: usage.waitingRuns })}</span>
        </div>
      )}

      <section className="mv-table-card limit-section">
        <div className="limit-section-head">
          <h3><InfoTip text={t('limits.rateHint')} />{t('limits.rateTitle')}</h3>
          <span className="limit-live"><span className="limit-live-dot" />{t('limits.live')}</span>
        </div>

        {rateLimits.length === 0 ? (
          <p className="limit-empty">{t('limits.rateEmpty')}</p>
        ) : (
          <div className="mv-table-scroll">
            <table className="mv-table">
              <thead>
                <tr>
                  <th>{t('limits.columns.name')}</th>
                  <th>{t('limits.columns.limit')}</th>
                  <th>{t('limits.columns.thisWindow')}</th>
                  <th>{t('limits.columns.usedBy')}</th>
                  <th className="mv-table-actions">{t('common:fields.actions')}</th>
                </tr>
              </thead>
              <tbody>
                {rateLimits.map(limit => {
                  const live = rateUsage(limit.name)
                  const keys = live?.keys ?? []
                  const isOpen = expanded === limit.id

                  return (
                    <tr key={limit.id} className="mv-table-row is-clickable" onClick={() => openRate(limit)}>
                      <td>
                        <span className="mv-table-primary limit-name">{limit.name}</span>
                        {limit.description && <span className="mv-table-muted">{limit.description}</span>}
                      </td>
                      <td>
                        {t('limits.perWindow', { limit: limit.limit.toLocaleString(), window: t(`limits.windows.${WINDOWS[limit.window]}`) })}
                        {limit.perKey && <span className="limit-badge">{t('limits.perKeyBadge')}</span>}
                      </td>
                      <td onClick={e => e.stopPropagation()}>
                        {limit.perKey ? (
                          <>
                            <button type="button" className="limit-keys-toggle" onClick={() => setExpanded(isOpen ? null : limit.id)} disabled={keys.length === 0}>
                              <Icon name={isOpen ? 'expand_less' : 'expand_more'} size={16} />
                              {t('limits.keysActive', { n: keys.length })}
                            </button>
                            {isOpen && (
                              <ul className="limit-keys">
                                {keys.map(k => (
                                  <li key={k.key}>
                                    <code>{k.key || t('limits.emptyKey')}</code>
                                    <UsageBar used={k.used} limit={limit.limit} label={`${k.used.toLocaleString()} / ${limit.limit.toLocaleString()}`} />
                                  </li>
                                ))}
                              </ul>
                            )}
                          </>
                        ) : (
                          <UsageBar used={live?.used ?? 0} limit={limit.limit} label={`${(live?.used ?? 0).toLocaleString()} / ${limit.limit.toLocaleString()}`} />
                        )}
                      </td>
                      <td>{t('limits.jobCount', { n: limit.jobCount })}</td>
                      <td className="mv-table-actions" onClick={e => e.stopPropagation()}>
                        <TableActions>
                          <ActionButton intent="edit" icon="edit" title={t('common:actions.edit')} onClick={() => openRate(limit)} />
                          <ActionButton intent="danger" icon="delete" title={t('common:actions.delete')} onClick={() => handleDelete('rate', limit)} />
                        </TableActions>
                      </td>
                    </tr>
                  )
                })}
              </tbody>
            </table>
          </div>
        )}
      </section>

      <section className="mv-table-card limit-section">
        <div className="limit-section-head">
          <h3><InfoTip text={t('limits.groupHint')} />{t('limits.groupTitle')}</h3>
        </div>

        {concurrencyLimits.length === 0 ? (
          <p className="limit-empty">{t('limits.groupEmpty')}</p>
        ) : (
          <div className="mv-table-scroll">
            <table className="mv-table">
              <thead>
                <tr>
                  <th>{t('limits.columns.name')}</th>
                  <th>{t('limits.columns.slots')}</th>
                  <th>{t('limits.columns.waiting')}</th>
                  <th>{t('limits.columns.usedBy')}</th>
                  <th className="mv-table-actions">{t('common:fields.actions')}</th>
                </tr>
              </thead>
              <tbody>
                {concurrencyLimits.map(group => {
                  const live = groupUsage(group.name)

                  return (
                    <tr key={group.id} className="mv-table-row is-clickable" onClick={() => openGroup(group)}>
                      <td>
                        <span className="mv-table-primary limit-name">{group.name}</span>
                        {group.description && <span className="mv-table-muted">{group.description}</span>}
                      </td>
                      <td><UsageBar used={live?.active ?? 0} limit={group.maxRuns} label={t('limits.activeOf', { active: live?.active ?? 0, max: group.maxRuns })} /></td>
                      <td>{live?.waiting ?? 0}</td>
                      <td>{t('limits.userCount', { n: group.userCount })}</td>
                      <td className="mv-table-actions" onClick={e => e.stopPropagation()}>
                        <TableActions>
                          <ActionButton intent="edit" icon="edit" title={t('common:actions.edit')} onClick={() => openGroup(group)} />
                          <ActionButton intent="danger" icon="delete" title={t('common:actions.delete')} onClick={() => handleDelete('group', group)} />
                        </TableActions>
                      </td>
                    </tr>
                  )
                })}
              </tbody>
            </table>
          </div>
        )}
      </section>

      {panel && (
        <div className="limit-panel-overlay" onClick={(e) => { if (e.target === e.currentTarget) closePanel() }}>
          <aside className="limit-panel" role="dialog" aria-modal="true" aria-labelledby="limitPanelTitle">
            <div className="form-modal-header">
              <h2 id="limitPanelTitle">
                {panel.kind === 'rate'
                  ? (panel.form.id ? t('limits.form.editRate') : t('limits.form.createRate'))
                  : (panel.form.id ? t('limits.form.editGroup') : t('limits.form.createGroup'))}
              </h2>
              <button className="modal-close-btn" onClick={closePanel} aria-label={t('common:actions.close')}>
                <Icon name="close" size={20} />
              </button>
            </div>

            <div className="form-modal-body" data-tour-scope="limits.form">
              {formError && <div className="form-error" role="alert"><Icon name="error" size={16} /><span>{formError}</span></div>}

              <div className="form-group">
                <label htmlFor="limitName"><InfoTip text={t('limits.form.nameHint')} />{t('limits.columns.name')} *</label>
                <input id="limitName" type="text" className="form-input" value={panel.form.name} maxLength={100} autoComplete="off" spellCheck={false}
                  placeholder={panel.kind === 'rate' ? 'erp-api' : 'erp-db'} onChange={e => setField('name', e.target.value)} />
              </div>

              {panel.kind === 'rate' ? (
                <>
                  <div className="limit-row">
                    <div className="form-group">
                      <label htmlFor="limitUnits"><InfoTip text={t('limits.form.limitHint')} />{t('limits.form.limit')} *</label>
                      <input id="limitUnits" type="number" className="form-input" min={1} value={panel.form.limit} onChange={e => setField('limit', e.target.value)} />
                    </div>
                    <div className="form-group">
                      <label htmlFor="limitWindow"><InfoTip text={t('limits.form.windowHint')} />{t('limits.form.window')}</label>
                      <Select id="limitWindow" className="form-input" value={panel.form.window} onChange={e => setField('window', Number(e.target.value))}>
                        {WINDOWS.map((w, i) => <option key={w} value={i}>{t(`limits.windows.${w}`)}</option>)}
                      </Select>
                    </div>
                  </div>

                  <div className="form-group">
                    <label className="limit-check mv-switch">
                      <input type="checkbox" checked={panel.form.perKey} onChange={e => setField('perKey', e.target.checked)} />
                      <InfoTip text={t('limits.form.perKeyHint', { example: '{{input.customerId}}' })} />
                      <span>{t('limits.form.perKey')}</span>
                    </label>
                  </div>
                </>
              ) : (
                <div className="form-group">
                  <label htmlFor="limitMaxRuns"><InfoTip text={t('limits.form.maxRunsHint')} />{t('limits.form.maxRuns')} *</label>
                  <input id="limitMaxRuns" type="number" className="form-input" min={1} max={10000} value={panel.form.maxRuns} onChange={e => setField('maxRuns', e.target.value)} />
                </div>
              )}

              <div className="form-group">
                <label htmlFor="limitDescription">{t('common:fields.description')}</label>
                <textarea id="limitDescription" className="form-input" rows={3} maxLength={500} value={panel.form.description} onChange={e => setField('description', e.target.value)} />
              </div>

              <div className="limit-usage-help">
                <Icon name="lightbulb" size={16} />
                <span>{panel.kind === 'rate' ? t('limits.form.rateUse') : t('limits.form.groupUse')}</span>
              </div>
            </div>

            <div className="form-modal-footer">
              <button className="btn-cancel" onClick={closePanel} disabled={saving}>{t('common:actions.cancel')}</button>
              <button className="btn-submit" data-tour="limits.save" onClick={handleSave} disabled={saving}>
                {saving ? t('common:state.saving') : t('common:actions.save')}
              </button>
            </div>
          </aside>
        </div>
      )}
    </div>
  )
}

export default LimitList
