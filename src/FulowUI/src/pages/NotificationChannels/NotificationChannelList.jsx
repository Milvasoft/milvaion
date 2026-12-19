import { useState, useEffect, useCallback } from 'react'
import { Link } from 'react-router-dom'
import { useTranslation, Trans } from 'react-i18next'
import notificationChannelService from '../../services/notificationChannelService'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import Modal from '../../components/Modal'
import Select from '../../components/Select'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import TableActions, { ActionButton } from '../../components/TableActions'
import { TableEmpty, TableFooter } from '../../components/TableParts'
// Shared styling: list and form (.role-list), banner (.secret-list), form details (.identity-provider-list).
import '../UserManagement/RoleList.css'
import '../Secrets/SecretList.css'
import '../IdentityProviders/IdentityProviderList.css'
import { PageHeader } from '../Settings/SettingsHubParts'
import ConfiguredChannelsTable from './ConfiguredChannelsTable'
import { configuredChannelRows, emptyMessage } from './configuredChannels'
import useDataChanged from '../../hooks/useDataChanged'

const EMAIL = 0
const TELEGRAM = 3
const NOTIFIKE = 6
const WEBHOOK = 7

// In the order they are offered. The value is the enum number, the key its name. A labelKey is
// translated where the label is shown; the others are product names.
const TYPES = [
  { value: EMAIL, key: 'Email', labelKey: 'types.email' },
  { value: 1, key: 'Slack', label: 'Slack' },
  { value: 2, key: 'Teams', label: 'Microsoft Teams' },
  { value: TELEGRAM, key: 'Telegram', label: 'Telegram' },
  { value: 4, key: 'GoogleChat', label: 'Google Chat' },
  { value: 5, key: 'Crewhall', label: 'Crewhall' },
  { value: WEBHOOK, key: 'Webhook', label: 'Webhook' },
  { value: NOTIFIKE, key: 'Notifike', labelKey: 'types.notifike' },
]

const typeOf = (channel) => TYPES.find(t => t.value === channel.type || t.key === channel.type) ?? TYPES[0]

const typeLabel = (type, t) => (type.labelKey ? t(type.labelKey) : type.label)

const emptySettings = () => ({
  webhookUrl: '', signingSecret: '', botToken: '', chatId: '', smtpHost: '', smtpPort: 587, useSsl: true, smtpUser: '', smtpPassword: '',
  from: '', displayName: '', recipients: '', baseUrl: '', apiKey: '',
})

const emptyForm = () => ({ type: EMAIL, name: '', enabled: true, projectId: null, settings: emptySettings() })

function NotificationChannelList() {
  const { t } = useTranslation('notifications')
  const [channels, setChannels] = useState([])
  const [projects, setProjects] = useState([])
  const [configured, setConfigured] = useState([])
  const [canManageAll, setCanManageAll] = useState(false)
  const [encryptionReady, setEncryptionReady] = useState(true)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const [testingId, setTestingId] = useState(null)

  const [showFormModal, setShowFormModal] = useState(false)
  const [editing, setEditing] = useState(null)
  const [formData, setFormData] = useState(emptyForm())
  const [formLoading, setFormLoading] = useState(false)
  const [formError, setFormError] = useState('')

  const { modalProps, showConfirm, showSuccess, showError } = useModal()

  const loadChannels = useCallback(async () => {
    try {
      setError(null)
      const response = await notificationChannelService.getAll()
      const data = response?.data || response
      setChannels(data?.channels || [])
      setProjects(data?.projects || [])
      setConfigured(configuredChannelRows(data))
      setCanManageAll(data?.canManageAllProjects === true)
      setEncryptionReady(data?.encryptionConfigured === true)
    } catch (err) {
      setError(getApiErrorMessage(err, t('errors.load')))
    } finally {
      setLoading(false)
    }
  }, [t])

  useDataChanged(() => loadChannels())

  useEffect(() => {
    loadChannels()
  }, [loadChannels])

  const closeForm = () => {
    // Drop a typed secret as soon as the form closes.
    setFormData(emptyForm())
    setShowFormModal(false)
  }

  const openCreate = () => {
    setEditing(null)
    // Only a super admin may leave the project open.
    setFormData({ ...emptyForm(), projectId: canManageAll ? null : projects[0]?.id ?? null })
    setFormError('')
    setShowFormModal(true)
  }

  const openEdit = (channel) => {
    const settings = emptySettings()
    Object.keys(settings).forEach(key => { if (channel.settings?.[key] != null) settings[key] = channel.settings[key] })
    settings.recipients = (channel.settings?.recipients || []).join(', ')

    setEditing(channel)
    setFormData({ type: typeOf(channel).value, name: channel.name, enabled: channel.enabled, projectId: channel.projectId ?? null, settings })
    setFormError('')
    setShowFormModal(true)
  }

  const projectName = (id) => projects.find(p => p.id === id)?.name ?? t('projectFallback', { id })

  const handleTest = async (channel) => {
    const confirmed = await showConfirm(t('test.message', { name: channel.name }), t('test.title'), t('test.send'), t('common:actions.cancel'))
    if (!confirmed) return

    setTestingId(channel.id)
    try {
      const response = await notificationChannelService.test(channel.id)
      const result = response?.data
      if (result?.success) {
        reportToTour('test message sent')
        await showSuccess(result.message, channel.name)
      } else await showError(result?.message || t('errors.test'), channel.name)
    } catch (err) {
      await showError(getApiErrorMessage(err, t('errors.test')), channel.name)
    } finally {
      setTestingId(null)
    }
  }

  const handleDelete = async (channel) => {
    const confirmed = await showConfirm(
      t('delete.message', { name: channel.name }),
      t('delete.title'),
      t('common:actions.delete'),
      t('common:actions.cancel')
    )
    if (!confirmed) return

    try {
      await notificationChannelService.delete(channel.id)
      reportToTour('notification channel deleted')
      await loadChannels()
      await showSuccess(t('toast.deleted'))
    } catch (err) {
      await showError(getApiErrorMessage(err, t('errors.delete')))
    }
  }

  const handleSubmit = async () => {
    setFormLoading(true)
    setFormError('')

    const payload = {
      name: formData.name.trim(),
      enabled: formData.enabled,
      settings: {
        ...formData.settings,
        smtpPort: Number(formData.settings.smtpPort) || 0,
        recipients: formData.settings.recipients.split(',').map(r => r.trim()).filter(Boolean),
      },
    }

    try {
      if (editing) await notificationChannelService.update(editing.id, payload)
      else await notificationChannelService.create({ type: formData.type, projectId: formData.projectId, ...payload })

      reportToTour('notification channel saved')
      closeForm()
      await loadChannels()
      await showSuccess(editing ? t('toast.updated') : t('toast.created'))
    } catch (err) {
      setFormError(getApiErrorMessage(err, t('errors.save')))
    } finally {
      setFormLoading(false)
    }
  }

  const setSetting = (key, value) => setFormData(prev => ({ ...prev, settings: { ...prev.settings, [key]: value } }))

  const field = (key, label, options = {}) => {
    const stored = options.secret && editing?.storedSecrets?.includes(key)

    return (
      <div className="form-group">
        <label htmlFor={`channel-${key}`}>{options.hint && <InfoTip text={options.hint} />}{label}</label>
        <input
          id={`channel-${key}`}
          type={options.secret ? 'password' : options.type || 'text'}
          className="form-input"
          value={formData.settings[key]}
          onChange={(e) => setSetting(key, e.target.value)}
          placeholder={stored ? t('form.keepCurrent') : options.placeholder}
          autoComplete={options.secret ? 'new-password' : 'off'}
          spellCheck={false}
        />
      </div>
    )
  }

  const settingsFields = () => {
    switch (formData.type) {
      case EMAIL:
        return (
          <>
            <div className="provider-fields">
              {field('smtpHost', `${t('form.smtpHost')} *`, { placeholder: 'smtp.example.com' })}
              {field('smtpPort', `${t('form.port')} *`, { type: 'number' })}
              {field('smtpUser', t('form.user'), { hint: t('form.userHint') })}
              {field('smtpPassword', t('common:fields.password'), { secret: true, hint: t('form.passwordHint') })}
              {field('from', `${t('form.from')} *`, { placeholder: 'alerts@example.com' })}
              {field('displayName', t('form.displayName'))}
            </div>
            <div className="form-group">
              <label className="provider-check mv-switch">
                <input type="checkbox" checked={formData.settings.useSsl} onChange={(e) => setSetting('useSsl', e.target.checked)} />
                <span>{t('form.useSsl')}</span>
              </label>
            </div>
            {field('recipients', `${t('form.recipients')} *`, { placeholder: 'ops@example.com, dev@example.com', hint: t('form.recipientsHint') })}
          </>
        )
      case TELEGRAM:
        return (
          <>
            {field('botToken', `${t('form.botToken')} *`, { secret: true, hint: t('form.secretHint') })}
            {field('chatId', `${t('form.chatId')} *`, { placeholder: t('form.chatIdPlaceholder'), hint: t('form.chatIdHint') })}
          </>
        )
      case NOTIFIKE:
        return (
          <>
            {field('baseUrl', `${t('form.address')} *`, { placeholder: 'https://api.notifike.example.com' })}
            {field('apiKey', `${t('form.apiKey')} *`, { secret: true, hint: t('form.apiKeyHint') })}
            {field('recipients', `${t('form.recipients')} *`, { placeholder: 'ops@example.com, dev@example.com', hint: t('form.recipientsHint') })}
          </>
        )
      case WEBHOOK:
        return (
          <>
            {field('webhookUrl', `${t('form.address')} *`, { secret: true, hint: t('form.secretHint') })}
            {field('signingSecret', t('form.signingSecret'), { secret: true, hint: t('form.signingSecretHint') })}
          </>
        )
      default:
        return field('webhookUrl', `${t('form.webhookAddress')} *`, { secret: true, hint: t('form.webhookHint') })
    }
  }

  const empty = emptyMessage(configured)

  if (loading) return <SkeletonTable rows={4} columns={4} />
  if (error) return <div className="error">{error}</div>

  return (
    <div className="page role-list secret-list identity-provider-list">
      <Modal {...modalProps} />

      <PageHeader icon="campaign" title={t('title')} count={channels.length}>
        <button className="create-btn" data-tour="notification-channels.new" onClick={openCreate} disabled={!encryptionReady} title={encryptionReady ? undefined : t('noEncryptionKey')}>
          <Icon name="add" size={18} />
          <span>{t('add')}</span>
        </button>
      </PageHeader>

      {!encryptionReady && (
        <div className="secret-banner is-warning">
          <Icon name="warning" size={20} />
          <span>
            <Trans
              t={t}
              i18nKey="encryptionWarning"
              values={{ variable: 'FulowConfig__Secrets__Database__EncryptionKey', command: 'openssl rand -base64 32' }}
              components={{ code: <code /> }}
            />
          </span>
        </div>
      )}

      <div className="secret-banner">
        <Icon name="info" size={20} />
        <span>
          <Trans t={t} i18nKey="banner" components={{ navlink: <Link to="/settings/alert-rules" /> }} />
        </span>
      </div>

      <div className="mv-table-card">
        <div className="mv-table-scroll">
          <table className="mv-table">
            <thead>
              <tr>
                <th>{t('columns.channel')}</th>
                <th>{t('common:fields.type')}</th>
                <th>{t('common:fields.status')}</th>
                <th className="mv-table-actions">{t('common:fields.actions')}</th>
              </tr>
            </thead>
            <tbody>
              {channels.length === 0 && <TableEmpty colSpan={4} icon="campaign" message={t(empty.key, { count: empty.count })} />}
              {channels.map(channel => (
                <tr key={channel.id} className="mv-table-row is-clickable" onClick={() => openEdit(channel)}>
                  <td>
                    <span className="mv-table-primary">{channel.name}</span>
                    {channel.projectId != null && <span className="mv-table-muted">{projectName(channel.projectId)}</span>}
                  </td>
                  <td>{typeLabel(typeOf(channel), t)}</td>
                  <td>
                    <div className="provider-badges">
                      <span className={`ds-badge ${channel.enabled ? 'ds-badge-success' : 'ds-badge-neutral'}`}>{channel.enabled ? t('common:values.enabled') : t('common:values.disabled')}</span>
                      {channel.settingsUnreadable && <span className="ds-badge ds-badge-error">{t('settingsUnreadable')}</span>}
                    </div>
                  </td>
                  <td className="mv-table-actions">
                    <TableActions>
                      <ActionButton
                        intent="primary"
                        icon={testingId === channel.id ? 'sync' : 'send'}
                        title={t('sendTest')}
                        data-tour="notification-channels.test"
                        onClick={() => handleTest(channel)}
                        disabled={testingId !== null}
                        spinning={testingId === channel.id}
                      />
                      <ActionButton intent="edit" icon="edit" title={t('common:actions.edit')} onClick={() => openEdit(channel)} />
                      <ActionButton intent="danger" icon="delete" title={t('common:actions.delete')} onClick={() => handleDelete(channel)} />
                    </TableActions>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>

        <TableFooter totalCount={channels.length} noun={t('noun')} />
      </div>

      <ConfiguredChannelsTable rows={configured} />

      {showFormModal && (
        <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) closeForm() }}>
          <div className="form-modal provider-form-modal" role="dialog" aria-modal="true" aria-label={editing ? t('form.editTitle') : t('add')}>
            <div className="form-modal-header">
              <h2>{editing ? t('form.editTitle') : t('add')}</h2>
              <button className="modal-close-btn" onClick={closeForm} aria-label={t('common:actions.close')}>
                <Icon name="close" size={20} />
              </button>
            </div>

            <div className="form-modal-body" data-tour-scope="notification-channels.form">
              {formError && <div className="form-error" role="alert"><Icon name="error" size={16} /><span>{formError}</span></div>}

              <div className="form-group">
                <label htmlFor="channelType">{t('common:fields.type')}</label>
                <Select
                  id="channelType"
                  value={formData.type}
                  disabled={!!editing}
                  onChange={(e) => setFormData(prev => ({ ...prev, type: Number(e.target.value), settings: emptySettings() }))}
                >
                  {TYPES.map(type => <option key={type.value} value={type.value}>{typeLabel(type, t)}</option>)}
                </Select>
              </div>

              <div className="form-group">
                <label htmlFor="channelName"><InfoTip text={t('form.nameHint')} />{t('common:fields.name')} *</label>
                <input
                  id="channelName"
                  type="text"
                  className="form-input"
                  value={formData.name}
                  onChange={(e) => setFormData(prev => ({ ...prev, name: e.target.value }))}
                  placeholder={t('form.namePlaceholder')}
                  autoComplete="off"
                />
              </div>

              <div className="form-group">
                <label htmlFor="channelProject"><InfoTip text={t('form.projectHint')} />{t('form.project')}</label>
                <Select
                  id="channelProject"
                  value={formData.projectId ?? ''}
                  disabled={!!editing || !canManageAll}
                  onChange={(e) => setFormData(prev => ({ ...prev, projectId: e.target.value ? Number(e.target.value) : null }))}
                >
                  {(canManageAll || formData.projectId === null) && <option value="">{t('form.allProjects')}</option>}
                  {projects.map(project => <option key={project.id} value={project.id}>{project.name}</option>)}
                </Select>
              </div>

              <div className="form-group">
                <label className="provider-check mv-switch">
                  <input type="checkbox" checked={formData.enabled} onChange={(e) => setFormData(prev => ({ ...prev, enabled: e.target.checked }))} />
                  <span>{t('common:values.enabled')}</span>
                </label>
              </div>

              {settingsFields()}
            </div>

            <div className="form-modal-footer">
              <button className="btn-cancel" onClick={closeForm}>{t('common:actions.cancel')}</button>
              <button className="btn-submit" data-tour="notification-channels.save" onClick={handleSubmit} disabled={formLoading || !encryptionReady}>
                {formLoading ? t('common:state.saving') : (editing ? t('update') : t('add'))}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  )
}

export default NotificationChannelList
