import { useState, useEffect, useCallback } from 'react'
import aiConnectionService from '../../services/aiConnectionService'
import secretService from '../../services/secretService'
import Icon from '../../components/Icon'
import Modal from '../../components/Modal'
import Select from '../../components/Select'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import AuditInfoCard from '../../components/AuditInfoCard'
import TableActions, { ActionButton } from '../../components/TableActions'
import { TableEmpty, TableToolbar, TableSearch, TableFooter } from '../../components/TableParts'
// Shared list-page styling (header, table, form modal) lives in RoleList.css, scoped under .role-list.
import '../UserManagement/RoleList.css'
import '../Secrets/SecretList.css'
import './AiConnectionList.css'

const NAME_PATTERN = /^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$/

const OPENAI_COMPATIBLE = 3

// Values of AiConnectionProvider on the API.
const PROVIDERS = [
  { value: 0, label: 'Anthropic' },
  { value: 1, label: 'OpenAI' },
  { value: 2, label: 'Gemini' },
  { value: OPENAI_COMPATIBLE, label: 'OpenAI-compatible' }
]

const providerLabel = (provider) => PROVIDERS.find(p => p.value === Number(provider))?.label || provider

const emptyForm = () => ({
  name: '', description: '', provider: 0, baseUrl: '', defaultModel: '', models: '', secretName: '',
  inputPricePerMillion: '', outputPricePerMillion: '', isEnabled: true, allowPrivateAddress: false
})

const toNumber = (text) => (text === '' || text === null ? null : Number(text))

function AiConnectionList() {
  const [connections, setConnections] = useState([])
  const [secretNames, setSecretNames] = useState(null)
  const [canChooseSecretTarget, setCanChooseSecretTarget] = useState(false)
  const [canAllowPrivateAddress, setCanAllowPrivateAddress] = useState(false)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const [searchTerm, setSearchTerm] = useState('')
  const [debouncedSearchTerm, setDebouncedSearchTerm] = useState('')
  const [testingId, setTestingId] = useState(null)

  const [showFormModal, setShowFormModal] = useState(false)
  const [editing, setEditing] = useState(null)
  const [formData, setFormData] = useState(emptyForm())
  const [formLoading, setFormLoading] = useState(false)
  const [formError, setFormError] = useState('')

  const { modalProps, showConfirm, showSuccess, showError } = useModal()

  useEffect(() => {
    const timer = setTimeout(() => setDebouncedSearchTerm(searchTerm), 400)
    return () => clearTimeout(timer)
  }, [searchTerm])

  useEffect(() => {
    aiConnectionService.getSettings()
      .then(response => {
        const settings = response?.data || response
        setCanChooseSecretTarget(settings?.canChooseSecretTarget === true)
        setCanAllowPrivateAddress(settings?.canAllowPrivateAddress === true)
      })
      .catch(() => setCanChooseSecretTarget(false))
  }, [])

  const loadConnections = useCallback(async () => {
    try {
      setError(null)

      const response = await aiConnectionService.getAll(debouncedSearchTerm ? { searchTerm: debouncedSearchTerm } : {})
      setConnections(response?.data?.data || response?.data || [])
    } catch (err) {
      setError(getApiErrorMessage(err, 'Failed to load AI connections'))
    } finally {
      // Only the first load has nothing to show; later the page stays, so that the search box keeps its focus.
      setLoading(false)
    }
  }, [debouncedSearchTerm])

  useEffect(() => {
    loadConnections()
  }, [loadConnections])

  // Without the permission to list secrets the name is typed by hand.
  const loadSecretNames = () => {
    secretService.getAll()
      .then(response => setSecretNames((response?.data?.data || response?.data || []).map(s => s.name)))
      .catch(() => setSecretNames(null))
  }

  const setField = (field, value) => setFormData(prev => ({ ...prev, [field]: value }))

  const openCreate = () => {
    setEditing(null)
    setFormData(emptyForm())
    setFormError('')
    setShowFormModal(true)
    loadSecretNames()
  }

  const openEdit = (connection) => {
    setEditing(connection)
    setFormData({
      name: connection.name,
      description: connection.description || '',
      provider: Number(connection.provider),
      baseUrl: connection.baseUrl || '',
      defaultModel: connection.defaultModel || '',
      models: (connection.models || []).join('\n'),
      secretName: connection.secretName || '',
      inputPricePerMillion: connection.inputPricePerMillion ?? '',
      outputPricePerMillion: connection.outputPricePerMillion ?? '',
      isEnabled: connection.isEnabled,
      allowPrivateAddress: connection.allowPrivateAddress === true
    })
    setFormError('')
    setShowFormModal(true)
    loadSecretNames()
  }

  const handleTest = async (connection) => {
    setTestingId(connection.id)

    try {
      const response = await aiConnectionService.test(connection.id)
      const result = response?.data

      if (response?.isSuccess === false) {
        await showError(response.messages?.[0]?.message || 'The connection could not be tested.')
      } else if (result?.succeeded) {
        await showSuccess(`${result.model || connection.defaultModel} answered in ${result.durationMs} ms (${result.inputTokens ?? 0} input, ${result.outputTokens ?? 0} output tokens).`)
      } else {
        await showError(result?.error || 'The provider did not answer.')
      }
    } catch (err) {
      await showError(getApiErrorMessage(err, 'The connection could not be tested.'))
    } finally {
      setTestingId(null)
    }
  }

  const handleDelete = async (connection) => {
    const confirmed = await showConfirm(
      `"${connection.name}" will be deleted permanently. Jobs that use it fall back to the worker's own configuration of that name, or fail. The secret that holds its key is kept.`,
      'Delete AI Connection',
      'Delete',
      'Cancel'
    )
    if (!confirmed) return

    try {
      const response = await aiConnectionService.delete(connection.id)
      if (response?.isSuccess === false) {
        await showError(response.messages?.[0]?.message || 'Failed to delete the AI connection.')
        return
      }
      await loadConnections()
      await showSuccess('AI connection deleted')
    } catch (err) {
      await showError(getApiErrorMessage(err, 'Failed to delete the AI connection.'))
    }
  }

  const isCompatible = Number(formData.provider) === OPENAI_COMPATIBLE

  const validate = () => {
    if (!editing && !NAME_PATTERN.test(formData.name.trim())) return "Name may contain letters, digits, '.', '-' and '_' and must start with a letter or digit."
    if (!formData.defaultModel.trim()) return 'Default model is required.'
    if (!isCompatible && !formData.secretName.trim()) return 'Choose the secret that holds the API key.'
    if (isCompatible && !formData.baseUrl.trim()) return 'Base URL is required for an OpenAI-compatible connection.'
    return ''
  }

  const handleSubmit = async () => {
    const problem = validate()
    if (problem) {
      setFormError(problem)
      return
    }

    setFormLoading(true)
    setFormError('')

    const payload = {
      description: formData.description,
      provider: Number(formData.provider),
      baseUrl: formData.baseUrl.trim() || null,
      defaultModel: formData.defaultModel.trim(),
      models: formData.models.split(/[\n,]/).map(m => m.trim()).filter(Boolean),
      secretName: formData.secretName.trim() || null,
      inputPricePerMillion: toNumber(formData.inputPricePerMillion),
      outputPricePerMillion: toNumber(formData.outputPricePerMillion),
      isEnabled: formData.isEnabled,
      allowPrivateAddress: formData.allowPrivateAddress
    }

    try {
      const response = editing
        ? await aiConnectionService.update(editing.id, payload)
        : await aiConnectionService.create({ name: formData.name.trim(), ...payload })

      if (response?.isSuccess === false) {
        setFormError(response.messages?.map(m => m.message).join(' ') || 'Failed to save the AI connection.')
        return
      }

      setShowFormModal(false)
      loadConnections()
      await showSuccess(editing ? 'AI connection updated' : 'AI connection created')
    } catch (err) {
      setFormError(getApiErrorMessage(err, 'Failed to save the AI connection.'))
    } finally {
      setFormLoading(false)
    }
  }

  if (loading) return <SkeletonTable rows={8} columns={5} />
  if (error && connections.length === 0 && !searchTerm) return <div className="error">{error}</div>

  // Keeps a secret that was deleted meanwhile visible in the list.
  const secretOptions = secretNames && formData.secretName && !secretNames.includes(formData.secretName)
    ? [formData.secretName, ...secretNames]
    : secretNames

  return (
    <div className="page role-list secret-list ai-connection-list">
      <Modal {...modalProps} />

      <div className="page-header">
        <h1>
          <Icon name="smart_toy" size={28} />
          <span>AI Connections</span>
          <span>({connections.length})</span>
        </h1>
        {canChooseSecretTarget && (
          <button className="create-btn" onClick={openCreate}>
            <Icon name="add" size={18} />
            <span>Create Connection</span>
          </button>
        )}
      </div>

      <div className="secret-banner">
        <Icon name="info" size={20} />
        <span>
          Connect your own AI providers. The API key is kept in a secret of this project; a connection only names that secret.
          AI jobs use a connection with <code>{'"connection": "name"'}</code> in their job data.
        </span>
      </div>

      {connections.length === 0 && !searchTerm && !debouncedSearchTerm ? (
        <div className="empty-state-card">
          <div className="empty-icon">
            <Icon name="smart_toy" size={64} />
          </div>
          <h3>No AI Connections Yet</h3>
          <p>Store the provider&apos;s key on the Secrets page, then create a connection that uses it.</p>
          {canChooseSecretTarget && <button className="empty-action-btn" onClick={openCreate}>Create Your First Connection</button>}
        </div>
      ) : (
        <div className="mv-table-card">
          <TableToolbar>
            <TableSearch value={searchTerm} onChange={setSearchTerm} placeholder="Search connections…" />
          </TableToolbar>

          <div className="mv-table-scroll">
            <table className="mv-table">
              <thead>
                <tr>
                  <th>Connection</th>
                  <th>Provider</th>
                  <th>Default model</th>
                  <th>Secret</th>
                  <th className="mv-table-actions">Actions</th>
                </tr>
              </thead>
              <tbody>
                {connections.length === 0 && <TableEmpty colSpan={5} icon="smart_toy" message={error || 'No connection matches the search.'} />}
                {connections.map(connection => (
                  <tr key={connection.id} className="mv-table-row is-clickable" onClick={() => openEdit(connection)}>
                    <td>
                      <span className="mv-table-primary">{connection.name}</span>
                      {connection.description && <span className="mv-table-muted">{connection.description}</span>}
                      {!connection.isEnabled && <span className="mv-table-muted ai-connection-disabled">Disabled</span>}
                    </td>
                    <td>
                      {providerLabel(connection.provider)}
                      {connection.baseUrl && <span className="mv-table-muted">{connection.baseUrl}{connection.allowPrivateAddress ? " · private address allowed" : ""}</span>}
                    </td>
                    <td>
                      {connection.defaultModel}
                      {connection.models?.length > 0 && <span className="mv-table-muted">{connection.models.join(', ')}</span>}
                    </td>
                    <td>{connection.secretName || '—'}</td>
                    <td className="mv-table-actions">
                      <TableActions>
                        <ActionButton
                          intent="primary"
                          icon={testingId === connection.id ? 'progress_activity' : 'network_check'}
                          title="Test (sends one short prompt to the provider)"
                          onClick={() => handleTest(connection)}
                          disabled={testingId !== null}
                          spinning={testingId === connection.id}
                        />
                        <ActionButton intent="edit" icon="edit" title="Edit" onClick={() => openEdit(connection)} />
                        <ActionButton intent="danger" icon="delete" title="Delete" onClick={() => handleDelete(connection)} />
                      </TableActions>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>

          <TableFooter totalCount={connections.length} noun="connections" />
        </div>
      )}

      {showFormModal && (
        <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) setShowFormModal(false) }}>
          <div className="form-modal ai-connection-form-modal">
            <div className="form-modal-header">
              <h2>{editing ? 'Edit AI Connection' : 'Create AI Connection'}</h2>
              <button className="modal-close-btn" onClick={() => setShowFormModal(false)}>
                <Icon name="close" size={20} />
              </button>
            </div>

            <div className="form-modal-body">
              {formError && <div className="form-error"><Icon name="error" size={16} /><span>{formError}</span></div>}

              <div className="ai-connection-row">
                <div className="form-group">
                  <label htmlFor="aiName">Name {!editing && '*'}</label>
                  <input
                    id="aiName"
                    type="text"
                    className="form-input"
                    value={formData.name}
                    onChange={(e) => setField('name', e.target.value)}
                    placeholder="e.g. claude"
                    disabled={!!editing}
                    autoComplete="off"
                    spellCheck={false}
                  />
                  <span className="field-hint">{editing ? 'The name cannot change, since jobs refer to it.' : 'Jobs use it by this name. Names are not case-sensitive.'}</span>
                </div>

                {canChooseSecretTarget && (
                  <div className="form-group">
                    <label htmlFor="aiProvider">Provider *</label>
                    <Select id="aiProvider" className="form-input" value={formData.provider} onChange={(e) => setField('provider', Number(e.target.value))}>
                      {PROVIDERS.map(p => <option key={p.value} value={p.value}>{p.label}</option>)}
                    </Select>
                  </div>
                )}
              </div>

              <div className="form-group">
                <label htmlFor="aiDescription">Description</label>
                <input id="aiDescription" type="text" className="form-input" value={formData.description} onChange={(e) => setField('description', e.target.value)} placeholder="What is this connection for?" />
              </div>

              {canChooseSecretTarget && (
                <>
                  <div className="form-group">
                    <label htmlFor="aiSecret">API key secret {!isCompatible && '*'}</label>
                    {secretOptions ? (
                      <Select id="aiSecret" className="form-input" value={formData.secretName} onChange={(e) => setField('secretName', e.target.value)}>
                        <option value="">{isCompatible ? 'No key' : 'Choose a secret'}</option>
                        {secretOptions.map(name => <option key={name} value={name}>{name}</option>)}
                      </Select>
                    ) : (
                      <input id="aiSecret" type="text" className="form-input" value={formData.secretName} onChange={(e) => setField('secretName', e.target.value)} placeholder="Name of the secret" autoComplete="off" spellCheck={false} />
                    )}
                    <span className="field-hint">The name of a secret of this project, not the key itself. Add the key on the Secrets page first.</span>
                  </div>

                  <div className="form-group">
                    <label htmlFor="aiBaseUrl">Base URL {isCompatible && '*'}</label>
                    <input id="aiBaseUrl" type="text" className="form-input" value={formData.baseUrl} onChange={(e) => setField('baseUrl', e.target.value)} placeholder={isCompatible ? 'http://ollama:11434/v1' : "Empty uses the provider's own address"} autoComplete="off" spellCheck={false} />
                    <span className="field-hint">The API key is sent to this address.</span>
                  </div>

                  {canAllowPrivateAddress && (
                    <div className="form-group">
                      <label className="ai-connection-check">
                        <input type="checkbox" checked={formData.allowPrivateAddress} onChange={(e) => setField('allowPrivateAddress', e.target.checked)} />
                        <span>Allow a private address</span>
                      </label>
                      <span className="field-hint">For a server in your network, such as Ollama. Link-local addresses stay blocked. A change of the base URL by someone who is not an administrator turns this off.</span>
                    </div>
                  )}
                </>
              )}

              {!canAllowPrivateAddress && formData.allowPrivateAddress && (
                <div className="form-group">
                  <span className="field-hint">An administrator allowed this connection a private address. Changing its provider or base URL turns that off.</span>
                </div>
              )}

              {!canChooseSecretTarget && (
                <span className="field-hint">Changing the provider, base URL or secret needs the <code>SecretManagement.Update</code> permission.</span>
              )}

              <div className="form-group">
                <label htmlFor="aiDefaultModel">Default model *</label>
                <input id="aiDefaultModel" type="text" className="form-input" value={formData.defaultModel} onChange={(e) => setField('defaultModel', e.target.value)} placeholder="e.g. claude-opus-5-5" autoComplete="off" spellCheck={false} />
              </div>

              <div className="form-group">
                <label htmlFor="aiModels">Other models</label>
                <textarea id="aiModels" className="form-input" rows={3} value={formData.models} onChange={(e) => setField('models', e.target.value)} placeholder="One per line" spellCheck={false} />
              </div>

              <div className="ai-connection-row">
                <div className="form-group">
                  <label htmlFor="aiInputPrice">Input price per million tokens</label>
                  <input id="aiInputPrice" type="number" min="0" step="any" className="form-input" value={formData.inputPricePerMillion} onChange={(e) => setField('inputPricePerMillion', e.target.value)} />
                </div>
                <div className="form-group">
                  <label htmlFor="aiOutputPrice">Output price per million tokens</label>
                  <input id="aiOutputPrice" type="number" min="0" step="any" className="form-input" value={formData.outputPricePerMillion} onChange={(e) => setField('outputPricePerMillion', e.target.value)} />
                </div>
              </div>

              <div className="form-group">
                <label className="ai-connection-check">
                  <input type="checkbox" checked={formData.isEnabled} onChange={(e) => setField('isEnabled', e.target.checked)} />
                  <span>Enabled</span>
                </label>
                <span className="field-hint">Jobs that use a disabled connection fail before they are sent to a worker.</span>
              </div>

              {editing?.auditInfo && <AuditInfoCard auditInfo={editing.auditInfo} inline />}
            </div>

            <div className="form-modal-footer">
              <button className="btn-cancel" onClick={() => setShowFormModal(false)}>Cancel</button>
              <button className="btn-submit" onClick={handleSubmit} disabled={formLoading}>
                {formLoading ? 'Saving...' : (editing ? 'Update Connection' : 'Create Connection')}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  )
}

export default AiConnectionList
