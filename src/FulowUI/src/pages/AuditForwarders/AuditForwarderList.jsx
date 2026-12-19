import { useState, useEffect, useCallback } from 'react'
import { useTranslation, Trans } from 'react-i18next'
import auditForwarderService from '../../services/auditForwarderService'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import Modal from '../../components/Modal'
import Select from '../../components/Select'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { userCan } from '../../utils/permissions'
import TableActions, { ActionButton } from '../../components/TableActions'
import { TableEmpty, TableFooter, TimeCell } from '../../components/TableParts'
// Shared styling: list and form (.role-list), banner (.secret-list), form details (.identity-provider-list).
import '../UserManagement/RoleList.css'
import '../Secrets/SecretList.css'
import '../IdentityProviders/IdentityProviderList.css'
import './AuditForwarderList.css'
import { PageHeader } from '../Settings/SettingsHubParts'
import {
  FORWARDER_TYPES, SYSLOG_PROTOCOLS, SYSLOG_FORMATS, HTTP_FORMATS, OUTCOMES,
  pick, destinationOf, emptySettings, formSettings, payloadSettings,
} from './auditForwarders'

const SYSLOG = 0
const HTTP = 1

const emptyForm = () => ({ type: SYSLOG, name: '', enabled: true, sendExistingLogs: false, settings: emptySettings() })

function AuditForwarderList() {
  const { t } = useTranslation('audit')
  const [forwarders, setForwarders] = useState([])
  const [lastChainIndex, setLastChainIndex] = useState(0)
  const [encryptionReady, setEncryptionReady] = useState(true)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const [testingId, setTestingId] = useState(null)

  const [showForm, setShowForm] = useState(false)
  const [editing, setEditing] = useState(null)
  const [formData, setFormData] = useState(emptyForm())
  const [formLoading, setFormLoading] = useState(false)
  const [formError, setFormError] = useState('')
  const [formTest, setFormTest] = useState(null)

  const { modalProps, showConfirm, showSuccess, showError } = useModal()

  const canCreate = userCan('AuditForwarderManagement.Create')
  const canUpdate = userCan('AuditForwarderManagement.Update')
  const canDelete = userCan('AuditForwarderManagement.Delete')

  const load = useCallback(async () => {
    try {
      setError(null)
      const response = await auditForwarderService.getAll()
      const data = response?.data || response
      setForwarders(data?.forwarders || [])
      setLastChainIndex(data?.lastChainIndex || 0)
      setEncryptionReady(data?.encryptionConfigured === true)
    } catch (err) {
      setError(getApiErrorMessage(err, t('errors.load')))
    } finally {
      setLoading(false)
    }
  }, [t])

  useEffect(() => {
    load()
    // Delivery moves on its own: the lag and the last delivery are refreshed while the page is open.
    const timer = setInterval(load, 15000)
    return () => clearInterval(timer)
  }, [load])

  const closeForm = () => {
    // Drop a typed credential as soon as the form closes.
    setFormData(emptyForm())
    setFormTest(null)
    setShowForm(false)
  }

  const openCreate = () => {
    setEditing(null)
    setFormData(emptyForm())
    setFormError('')
    setFormTest(null)
    setShowForm(true)
  }

  const openEdit = (forwarder) => {
    setEditing(forwarder)
    setFormData({ type: pick(FORWARDER_TYPES, forwarder.type).value, name: forwarder.name, enabled: forwarder.enabled, sendExistingLogs: false, settings: formSettings(forwarder) })
    setFormError('')
    setFormTest(null)
    setShowForm(true)
  }

  const handleTest = async (forwarder) => {
    setTestingId(forwarder.id)
    try {
      const response = await auditForwarderService.test({ forwarderId: forwarder.id })
      const result = response?.data
      if (result?.success) {
        reportToTour('test event sent')
        await showSuccess(t('test.sent'), forwarder.name)
      } else await showError(result?.error || t('errors.test'), forwarder.name)
    } catch (err) {
      await showError(getApiErrorMessage(err, t('errors.test')), forwarder.name)
    } finally {
      setTestingId(null)
    }
  }

  const handleFormTest = async () => {
    setFormTest({ running: true })
    try {
      const response = await auditForwarderService.test({ forwarderId: editing?.id ?? null, type: formData.type, settings: payloadSettings(formData.settings) })
      const result = response?.data
      if (result?.success) reportToTour('test event sent')
      setFormTest(result?.success ? { success: true } : { error: result?.error || t('errors.test') })
    } catch (err) {
      setFormTest({ error: getApiErrorMessage(err, t('errors.test')) })
    }
  }

  const handleDelete = async (forwarder) => {
    const confirmed = await showConfirm(t('delete.message', { name: forwarder.name }), t('delete.title'), t('common:actions.delete'), t('common:actions.cancel'))
    if (!confirmed) return

    try {
      await auditForwarderService.delete(forwarder.id)
      reportToTour('audit forwarder deleted')
      await load()
      await showSuccess(t('toast.deleted'))
    } catch (err) {
      await showError(getApiErrorMessage(err, t('errors.delete')))
    }
  }

  const handleSubmit = async () => {
    setFormLoading(true)
    setFormError('')

    const payload = { name: formData.name.trim(), enabled: formData.enabled, settings: payloadSettings(formData.settings) }

    try {
      if (editing) await auditForwarderService.update(editing.id, payload)
      else await auditForwarderService.create({ type: formData.type, sendExistingLogs: formData.sendExistingLogs, ...payload })

      reportToTour('audit forwarder saved')
      closeForm()
      await load()
      await showSuccess(editing ? t('toast.updated') : t('toast.created'))
    } catch (err) {
      setFormError(getApiErrorMessage(err, t('errors.save')))
    } finally {
      setFormLoading(false)
    }
  }

  const setSetting = (key, value) => {
    setFormTest(null)
    setFormData(prev => ({ ...prev, settings: { ...prev.settings, [key]: value } }))
  }

  const toggleOutcome = (value) => {
    const current = formData.settings.outcomes
    setSetting('outcomes', current.includes(value) ? current.filter(v => v !== value) : [...current, value])
  }

  const field = (key, label, options = {}) => (
    <div className="form-group">
      <label htmlFor={`forwarder-${key}`}>{options.hint && <InfoTip text={options.hint} />}{label}</label>
      <input
        id={`forwarder-${key}`}
        type={options.secret ? 'password' : options.type || 'text'}
        className="form-input"
        value={formData.settings[key]}
        onChange={(e) => setSetting(key, e.target.value)}
        placeholder={options.secret && editing?.hasAuthHeaderValue ? t('form.keepCurrent') : options.placeholder}
        autoComplete={options.secret ? 'new-password' : 'off'}
        spellCheck={false}
      />
    </div>
  )

  const choice = (key, label, list, hint) => (
    <div className="form-group">
      <label htmlFor={`forwarder-${key}`}>{hint && <InfoTip text={hint} />}{label}</label>
      <Select id={`forwarder-${key}`} value={formData.settings[key]} onChange={(e) => setSetting(key, Number(e.target.value))}>
        {list.map(item => <option key={item.value} value={item.value}>{item.labelKey ? t(item.labelKey) : item.label}</option>)}
      </Select>
    </div>
  )

  const credentialFields = () => (
    <div className="provider-fields">
      {field('authHeaderName', t('form.headerName'), { placeholder: 'Authorization', hint: t('form.headerNameHint') })}
      {field('authHeaderValue', t('form.headerValue'), { secret: true, hint: t('form.headerValueHint') })}
    </div>
  )

  const settingsFields = () => {
    const s = formData.settings

    if (formData.type === SYSLOG) {
      const protocol = pick(SYSLOG_PROTOCOLS, s.protocol)
      return (
        <>
          <div className="provider-fields">
            {field('host', `${t('form.host')} *`, { placeholder: 'siem.example.com' })}
            {field('port', t('form.port'), { type: 'number', placeholder: String(protocol.port) })}
            {choice('protocol', t('form.protocol'), SYSLOG_PROTOCOLS, protocol.key === 'Udp' ? t('form.udpHint') : undefined)}
            {choice('format', t('form.format'), SYSLOG_FORMATS)}
            {field('facility', t('form.facility'), { type: 'number', hint: t('form.facilityHint') })}
            {field('appName', t('form.appName'))}
          </div>
        </>
      )
    }

    return (
      <>
        {field('url', `${t('form.url')} *`, {
          placeholder: formData.type === HTTP ? 'https://splunk.example.com:8088/services/collector/event' : 'http://otel-collector:4318',
          hint: formData.type === HTTP ? t('form.urlHint') : t('form.otlpUrlHint'),
        })}
        {formData.type === HTTP && choice('httpFormat', t('form.format'), HTTP_FORMATS)}
        {formData.type === HTTP && pick(HTTP_FORMATS, s.httpFormat).key === 'SplunkHec' && (
          <div className="provider-fields">
            {field('splunkIndex', t('form.splunkIndex'))}
            {field('splunkSourceType', t('form.splunkSourceType'), { placeholder: 'fulow:audit' })}
          </div>
        )}
        {credentialFields()}
      </>
    )
  }

  const status = (forwarder) => {
    if (!forwarder.enabled) return <span className="ds-badge ds-badge-neutral">{t('common:values.disabled')}</span>
    if (!forwarder.settings) return <span className="ds-badge ds-badge-error">{t('status.unreadable')}</span>
    if (forwarder.consecutiveFailures > 0) return <span className="ds-badge ds-badge-error" title={forwarder.lastError || ''}>{t('status.failing', { count: forwarder.consecutiveFailures })}</span>
    if (forwarder.lag > 0) return <span className="ds-badge ds-badge-warning">{t('status.behind', { count: forwarder.lag })}</span>
    return <span className="ds-badge ds-badge-success">{t('status.upToDate')}</span>
  }

  if (loading) return <SkeletonTable rows={3} columns={5} />
  if (error) return <div className="error">{error}</div>

  return (
    <div className="page role-list secret-list identity-provider-list audit-forwarder-list">
      <Modal {...modalProps} />

      <PageHeader icon="shield_lock" title={t('title')} count={forwarders.length}>
        {canCreate && (
          <button className="create-btn" onClick={openCreate} data-tour="audit-forwarding.new" disabled={!encryptionReady} title={encryptionReady ? undefined : t('noEncryptionKey')}>
            <Icon name="add" size={18} />
            <span>{t('add')}</span>
          </button>
        )}
      </PageHeader>

      {!encryptionReady && (
        <div className="secret-banner is-warning">
          <Icon name="warning" size={20} />
          <span>
            <Trans t={t} i18nKey="encryptionWarning" values={{ variable: 'FulowConfig__Secrets__Database__EncryptionKey' }} components={{ code: <code /> }} />
          </span>
        </div>
      )}

      <div className="secret-banner">
        <Icon name="info" size={20} />
        <span>{t('banner', { count: lastChainIndex })}</span>
      </div>

      <div className="mv-table-card">
        <div className="mv-table-scroll">
          <table className="mv-table">
            <thead>
              <tr>
                <th>{t('columns.forwarder')}</th>
                <th>{t('common:fields.type')}</th>
                <th>{t('common:fields.status')}</th>
                <th className="mv-col-tight">{t('columns.lastDelivery')}</th>
                <th className="mv-table-actions">{t('common:fields.actions')}</th>
              </tr>
            </thead>
            <tbody>
              {forwarders.length === 0 && <TableEmpty colSpan={5} icon="shield_lock" message={t('empty')} />}
              {forwarders.map(forwarder => (
                <tr key={forwarder.id} className={`mv-table-row${canUpdate ? ' is-clickable' : ''}`} onClick={canUpdate ? () => openEdit(forwarder) : undefined}>
                  <td>
                    <span className="mv-table-primary">{forwarder.name}</span>
                    <span className="mv-table-muted audit-destination">{destinationOf(forwarder)}</span>
                    {forwarder.lastError && forwarder.consecutiveFailures > 0 && <span className="audit-last-error">{forwarder.lastError}</span>}
                  </td>
                  <td>{pick(FORWARDER_TYPES, forwarder.type).label}</td>
                  <td>{status(forwarder)}</td>
                  <td className="mv-col-tight">{forwarder.lastSuccessAt ? <TimeCell value={forwarder.lastSuccessAt} /> : <span className="mv-table-muted">{t('never')}</span>}</td>
                  <td className="mv-table-actions">
                    <TableActions>
                      {canUpdate && (
                        <ActionButton
                          intent="primary"
                          icon={testingId === forwarder.id ? 'sync' : 'send'}
                          title={t('sendTest')}
                          onClick={() => handleTest(forwarder)}
                          disabled={testingId !== null}
                          spinning={testingId === forwarder.id}
                        />
                      )}
                      {canUpdate && <ActionButton intent="edit" icon="edit" title={t('common:actions.edit')} onClick={() => openEdit(forwarder)} />}
                      {canDelete && <ActionButton intent="danger" icon="delete" title={t('common:actions.delete')} onClick={() => handleDelete(forwarder)} />}
                    </TableActions>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>

        <TableFooter totalCount={forwarders.length} noun={t('noun', { count: forwarders.length })} />
      </div>

      {showForm && (
        <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) closeForm() }}>
          <div className="form-modal provider-form-modal" role="dialog" aria-modal="true" aria-label={editing ? t('form.editTitle') : t('add')}>
            <div className="form-modal-header">
              <h2>{editing ? t('form.editTitle') : t('add')}</h2>
              <button className="modal-close-btn" onClick={closeForm} aria-label={t('common:actions.close')}>
                <Icon name="close" size={20} />
              </button>
            </div>

            <div className="form-modal-body" data-tour-scope="audit-forwarding.form">
              {formError && <div className="form-error" role="alert"><Icon name="error" size={16} /><span>{formError}</span></div>}

              <div className="form-group">
                <label htmlFor="forwarderType"><InfoTip text={t(`form.typeHint.${pick(FORWARDER_TYPES, formData.type).key}`)} />{t('common:fields.type')}</label>
                <Select
                  id="forwarderType"
                  value={formData.type}
                  disabled={!!editing}
                  onChange={(e) => { setFormTest(null); setFormData(prev => ({ ...prev, type: Number(e.target.value), settings: emptySettings() })) }}
                >
                  {FORWARDER_TYPES.map(type => <option key={type.value} value={type.value}>{type.label}</option>)}
                </Select>
              </div>

              <div className="form-group">
                <label htmlFor="forwarderName">{t('common:fields.name')} *</label>
                <input
                  id="forwarderName"
                  type="text"
                  className="form-input"
                  value={formData.name}
                  onChange={(e) => setFormData(prev => ({ ...prev, name: e.target.value }))}
                  placeholder={t('form.namePlaceholder')}
                  autoComplete="off"
                />
              </div>

              {settingsFields()}

              <div className="form-group">
                <label><InfoTip text={t('form.outcomesHint')} />{t('form.outcomes')}</label>
                <div className="audit-outcome-checks">
                  {OUTCOMES.map(outcome => (
                    <label key={outcome.value} className="provider-check">
                      <input type="checkbox" checked={formData.settings.outcomes.includes(outcome.value)} onChange={() => toggleOutcome(outcome.value)} />
                      <span>{t(`outcomes.${outcome.key}`)}</span>
                    </label>
                  ))}
                </div>
              </div>

              <div className="form-group">
                <label className="provider-check mv-switch">
                  <input type="checkbox" checked={formData.enabled} onChange={(e) => setFormData(prev => ({ ...prev, enabled: e.target.checked }))} />
                  <span>{t('common:values.enabled')}</span>
                </label>
              </div>

              {!editing && (
                <div className="form-group">
                  <label className="provider-check mv-switch">
                    <input type="checkbox" checked={formData.sendExistingLogs} onChange={(e) => setFormData(prev => ({ ...prev, sendExistingLogs: e.target.checked }))} />
                    <InfoTip text={t('form.sendExistingHint')} />
                    <span>{t('form.sendExisting', { count: lastChainIndex })}</span>
                  </label>
                </div>
              )}

              {formTest && !formTest.running && (
                <div className={formTest.success ? 'audit-test-result is-success' : 'form-error'} role={formTest.success ? 'status' : 'alert'}>
                  <Icon name={formTest.success ? 'check_circle' : 'error'} size={16} />
                  <span>{formTest.success ? t('test.sent') : formTest.error}</span>
                </div>
              )}
            </div>

            <div className="form-modal-footer">
              <button className="btn-cancel audit-test-btn" data-tour="audit-forwarding.test" onClick={handleFormTest} disabled={formTest?.running}>
                <Icon name={formTest?.running ? 'sync' : 'send'} size={16} />
                <span>{formTest?.running ? t('test.sending') : t('sendTest')}</span>
              </button>
              <span className="audit-footer-spacer" />
              <button className="btn-cancel" onClick={closeForm}>{t('common:actions.cancel')}</button>
              <button className="btn-submit" onClick={handleSubmit} data-tour="audit-forwarding.save" disabled={formLoading || !encryptionReady}>
                {formLoading ? t('common:state.saving') : (editing ? t('update') : t('add'))}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  )
}

export default AuditForwarderList
