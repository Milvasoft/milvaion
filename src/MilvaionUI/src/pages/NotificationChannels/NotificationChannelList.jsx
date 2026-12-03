import { useState, useEffect, useCallback } from 'react'
import { Link } from 'react-router-dom'
import notificationChannelService from '../../services/notificationChannelService'
import Icon from '../../components/Icon'
import Modal from '../../components/Modal'
import Select from '../../components/Select'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import TableActions, { ActionButton } from '../../components/TableActions'
import { TableEmpty, TableFooter } from '../../components/TableParts'
// Shared styling: list and form (.role-list), banner (.secret-list), form details (.identity-provider-list).
import '../UserManagement/RoleList.css'
import '../Secrets/SecretList.css'
import '../IdentityProviders/IdentityProviderList.css'
import { PageHeader } from '../Settings/SettingsHubParts'

const EMAIL = 0
const TELEGRAM = 3
const NOTIFIKE = 6
const WEBHOOK = 7

// In the order they are offered. The value is the enum number, the key its name.
const TYPES = [
  { value: EMAIL, key: 'Email', label: 'E-mail (SMTP)' },
  { value: 1, key: 'Slack', label: 'Slack' },
  { value: 2, key: 'Teams', label: 'Microsoft Teams' },
  { value: TELEGRAM, key: 'Telegram', label: 'Telegram' },
  { value: 4, key: 'GoogleChat', label: 'Google Chat' },
  { value: 5, key: 'Crewhall', label: 'Crewhall' },
  { value: WEBHOOK, key: 'Webhook', label: 'Webhook' },
  { value: NOTIFIKE, key: 'Notifike', label: 'Notifike (e-mail)' },
]

const typeOf = (channel) => TYPES.find(t => t.value === channel.type || t.key === channel.type) ?? TYPES[0]

const emptySettings = () => ({
  webhookUrl: '', signingSecret: '', botToken: '', chatId: '', smtpHost: '', smtpPort: 587, useSsl: true, smtpUser: '', smtpPassword: '',
  from: '', displayName: '', recipients: '', baseUrl: '', apiKey: '',
})

const emptyForm = () => ({ type: EMAIL, name: '', enabled: true, projectId: null, settings: emptySettings() })

const SECRET_HINT = 'Stored encrypted. It cannot be viewed after saving.'

function NotificationChannelList() {
  const [channels, setChannels] = useState([])
  const [projects, setProjects] = useState([])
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
      setCanManageAll(data?.canManageAllProjects === true)
      setEncryptionReady(data?.encryptionConfigured === true)
    } catch (err) {
      setError(getApiErrorMessage(err, 'Failed to load notification channels'))
    } finally {
      setLoading(false)
    }
  }, [])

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

  const projectName = (id) => projects.find(p => p.id === id)?.name ?? `Project ${id}`

  const handleTest = async (channel) => {
    const confirmed = await showConfirm(`A test message will be sent to "${channel.name}".`, 'Send Test Message', 'Send', 'Cancel')
    if (!confirmed) return

    setTestingId(channel.id)
    try {
      const response = await notificationChannelService.test(channel.id)
      const result = response?.data
      if (result?.success) await showSuccess(result.message, channel.name)
      else await showError(result?.message || 'The test failed.', channel.name)
    } catch (err) {
      await showError(getApiErrorMessage(err, 'The test failed.'), channel.name)
    } finally {
      setTestingId(null)
    }
  }

  const handleDelete = async (channel) => {
    const confirmed = await showConfirm(
      `"${channel.name}" will be deleted permanently. Alert rules that use it will skip it.`,
      'Delete Channel',
      'Delete',
      'Cancel'
    )
    if (!confirmed) return

    try {
      await notificationChannelService.delete(channel.id)
      await loadChannels()
      await showSuccess('Channel deleted')
    } catch (err) {
      await showError(getApiErrorMessage(err, 'Failed to delete the channel.'))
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

      closeForm()
      await loadChannels()
      await showSuccess(editing ? 'Channel updated' : 'Channel created')
    } catch (err) {
      setFormError(getApiErrorMessage(err, 'Failed to save the channel.'))
    } finally {
      setFormLoading(false)
    }
  }

  const setSetting = (key, value) => setFormData(prev => ({ ...prev, settings: { ...prev.settings, [key]: value } }))

  const field = (key, label, options = {}) => {
    const stored = options.secret && editing?.storedSecrets?.includes(key)

    return (
      <div className="form-group">
        <label htmlFor={`channel-${key}`}>{label}</label>
        <input
          id={`channel-${key}`}
          type={options.secret ? 'password' : options.type || 'text'}
          className="form-input"
          value={formData.settings[key]}
          onChange={(e) => setSetting(key, e.target.value)}
          placeholder={stored ? 'Leave empty to keep the current value' : options.placeholder}
          autoComplete={options.secret ? 'new-password' : 'off'}
          spellCheck={false}
        />
        {options.hint && <span className="field-hint">{options.hint}</span>}
      </div>
    )
  }

  const settingsFields = () => {
    switch (formData.type) {
      case EMAIL:
        return (
          <>
            <div className="provider-fields">
              {field('smtpHost', 'SMTP host *', { placeholder: 'smtp.example.com' })}
              {field('smtpPort', 'Port *', { type: 'number' })}
              {field('smtpUser', 'User', { hint: 'Empty uses the sender address.' })}
              {field('smtpPassword', 'Password', { secret: true, hint: 'Stored encrypted. Enter it again when the host, port or SSL setting changes.' })}
              {field('from', 'Sender address *', { placeholder: 'alerts@example.com' })}
              {field('displayName', 'Sender name')}
            </div>
            <div className="form-group">
              <label className="provider-check">
                <input type="checkbox" checked={formData.settings.useSsl} onChange={(e) => setSetting('useSsl', e.target.checked)} />
                <span>Use SSL/TLS</span>
              </label>
            </div>
            {field('recipients', 'Recipients *', { placeholder: 'ops@example.com, dev@example.com', hint: 'Comma-separated.' })}
          </>
        )
      case TELEGRAM:
        return (
          <>
            {field('botToken', 'Bot token *', { secret: true, hint: SECRET_HINT })}
            {field('chatId', 'Chat id *', { placeholder: '-1001234567890 or @channel', hint: 'Add the bot to the chat first.' })}
          </>
        )
      case NOTIFIKE:
        return (
          <>
            {field('baseUrl', 'Address *', { placeholder: 'https://api.notifike.example.com' })}
            {field('apiKey', 'API key *', { secret: true, hint: 'Stored encrypted. Enter it again when the address changes.' })}
            {field('recipients', 'Recipients *', { placeholder: 'ops@example.com, dev@example.com', hint: 'Comma-separated.' })}
          </>
        )
      case WEBHOOK:
        return (
          <>
            {field('webhookUrl', 'Address *', { secret: true, hint: SECRET_HINT })}
            {field('signingSecret', 'Signing secret', { secret: true, hint: 'Optional. Requests then carry an HMAC-SHA256 signature.' })}
          </>
        )
      default:
        return field('webhookUrl', 'Webhook address *', { secret: true, hint: 'It carries the key, so it is stored encrypted and cannot be viewed after saving.' })
    }
  }

  if (loading) return <SkeletonTable rows={4} columns={4} />
  if (error) return <div className="error">{error}</div>

  return (
    <div className="page role-list secret-list identity-provider-list">
      <Modal {...modalProps} />

      <PageHeader icon="campaign" title="Notification Channels" count={channels.length}>
        <button className="create-btn" onClick={openCreate} disabled={!encryptionReady} title={encryptionReady ? undefined : 'The server has no encryption key'}>
          <Icon name="add" size={18} />
          <span>Add Channel</span>
        </button>
      </PageHeader>

      {!encryptionReady && (
        <div className="secret-banner is-warning">
          <Icon name="warning" size={20} />
          <span>
            Channels cannot be saved on this server: it has no encryption key. Set <code>MilvaionConfig__Secrets__Database__EncryptionKey</code> to
            base64 of 32 random bytes (for example <code>openssl rand -base64 32</code>) on the API and restart it.
          </span>
        </div>
      )}

      <div className="secret-banner">
        <Icon name="info" size={20} />
        <span>
          A channel is a destination. It sends nothing on its own: <Link to="/settings/alert-rules">Alert rules</Link> choose which alert goes to which
          channel, among these and the ones in the configuration file. Dashboard notifications are always on.
        </span>
      </div>

      <div className="mv-table-card">
        <div className="mv-table-scroll">
          <table className="mv-table">
            <thead>
              <tr>
                <th>Channel</th>
                <th>Type</th>
                <th>Status</th>
                <th className="mv-table-actions">Actions</th>
              </tr>
            </thead>
            <tbody>
              {channels.length === 0 && <TableEmpty colSpan={4} icon="campaign" message="No notification channels yet." />}
              {channels.map(channel => (
                <tr key={channel.id} className="mv-table-row is-clickable" onClick={() => openEdit(channel)}>
                  <td>
                    <span className="mv-table-primary">{channel.name}</span>
                    {channel.projectId != null && <span className="mv-table-muted">{projectName(channel.projectId)}</span>}
                  </td>
                  <td>{typeOf(channel).label}</td>
                  <td>
                    <div className="provider-badges">
                      <span className={`ds-badge ${channel.enabled ? 'ds-badge-success' : 'ds-badge-neutral'}`}>{channel.enabled ? 'Enabled' : 'Disabled'}</span>
                      {channel.settingsUnreadable && <span className="ds-badge ds-badge-error">Settings unreadable</span>}
                    </div>
                  </td>
                  <td className="mv-table-actions">
                    <TableActions>
                      <ActionButton
                        intent="primary"
                        icon={testingId === channel.id ? 'sync' : 'send'}
                        title="Send test message"
                        onClick={() => handleTest(channel)}
                        disabled={testingId !== null}
                        spinning={testingId === channel.id}
                      />
                      <ActionButton intent="edit" icon="edit" title="Edit" onClick={() => openEdit(channel)} />
                      <ActionButton intent="danger" icon="delete" title="Delete" onClick={() => handleDelete(channel)} />
                    </TableActions>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>

        <TableFooter totalCount={channels.length} noun="channels" />
      </div>

      {showFormModal && (
        <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) closeForm() }}>
          <div className="form-modal provider-form-modal">
            <div className="form-modal-header">
              <h2>{editing ? 'Edit Channel' : 'Add Channel'}</h2>
              <button className="modal-close-btn" onClick={closeForm} aria-label="Close">
                <Icon name="close" size={20} />
              </button>
            </div>

            <div className="form-modal-body">
              {formError && <div className="form-error"><Icon name="error" size={16} /><span>{formError}</span></div>}

              <div className="form-group">
                <label htmlFor="channelType">Type</label>
                <Select
                  id="channelType"
                  value={formData.type}
                  disabled={!!editing}
                  onChange={(e) => setFormData(prev => ({ ...prev, type: Number(e.target.value), settings: emptySettings() }))}
                >
                  {TYPES.map(type => <option key={type.value} value={type.value}>{type.label}</option>)}
                </Select>
              </div>

              <div className="form-group">
                <label htmlFor="channelName">Name *</label>
                <input
                  id="channelName"
                  type="text"
                  className="form-input"
                  value={formData.name}
                  onChange={(e) => setFormData(prev => ({ ...prev, name: e.target.value }))}
                  placeholder="e.g. Ops team"
                  autoComplete="off"
                />
                <span className="field-hint">Alert rules refer to it by name, so renaming it affects them.</span>
              </div>

              <div className="form-group">
                <label htmlFor="channelProject">Project</label>
                <Select
                  id="channelProject"
                  value={formData.projectId ?? ''}
                  disabled={!!editing || !canManageAll}
                  onChange={(e) => setFormData(prev => ({ ...prev, projectId: e.target.value ? Number(e.target.value) : null }))}
                >
                  {(canManageAll || formData.projectId === null) && <option value="">All projects</option>}
                  {projects.map(project => <option key={project.id} value={project.id}>{project.name}</option>)}
                </Select>
                <span className="field-hint">A channel of one project gets every enabled alert of that project and nothing else. Alert rules cannot pick it. Fixed after creation.</span>
              </div>

              <div className="form-group">
                <label className="provider-check">
                  <input type="checkbox" checked={formData.enabled} onChange={(e) => setFormData(prev => ({ ...prev, enabled: e.target.checked }))} />
                  <span>Enabled</span>
                </label>
              </div>

              {settingsFields()}
            </div>

            <div className="form-modal-footer">
              <button className="btn-cancel" onClick={closeForm}>Cancel</button>
              <button className="btn-submit" onClick={handleSubmit} disabled={formLoading || !encryptionReady}>
                {formLoading ? 'Saving...' : (editing ? 'Update Channel' : 'Add Channel')}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  )
}

export default NotificationChannelList
