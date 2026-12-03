import { useState, useEffect, useCallback, useRef } from 'react'
import { Link } from 'react-router-dom'
import connectorService from '../../services/connectorService'
import secretService from '../../services/secretService'
import occurrenceService from '../../services/occurrenceService'
import Icon from '../../components/Icon'
import Modal from '../../components/Modal'
import Select from '../../components/Select'
import JsonEditor from '../../components/JsonEditor'
import JsonView from '../../components/JsonView'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { statusOf } from '../../utils/occurrenceStatus'
import AuditInfoCard from '../../components/AuditInfoCard'
import TableActions, { ActionButton } from '../../components/TableActions'
import { TableFooter } from '../../components/TableParts'
import { authOf, hasSecretUrl, jobDataFor, sampleInput } from './connectorModel'
// Shared list-page styling (header, table, form modal) lives in RoleList.css, scoped under .role-list.
import '../UserManagement/RoleList.css'
import '../Secrets/SecretList.css'
import '../AiConnections/AiConnectionList.css'
import './ConnectorList.css'

const NAME_PATTERN = /^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$/
const KEY_PATTERN = /^[a-z0-9][a-z0-9._-]{0,99}$/
const FINAL_STATUSES = [2, 3, 4, 5, 7]

const emptyForm = () => ({ name: '', connectorKey: '', description: '', baseUrl: '', auth: '', settings: {}, secrets: {}, isEnabled: true })

const dataOf = (response) => response?.data?.data ?? response?.data ?? response

function ConnectorList() {
  const [catalog, setCatalog] = useState([])
  const [connections, setConnections] = useState([])
  const [secretNames, setSecretNames] = useState(null)
  const [canChooseSecretTarget, setCanChooseSecretTarget] = useState(false)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)

  const [browsing, setBrowsing] = useState(null)

  const [showFormModal, setShowFormModal] = useState(false)
  const [editing, setEditing] = useState(null)
  const [formData, setFormData] = useState(emptyForm())
  const [formLoading, setFormLoading] = useState(false)
  const [formError, setFormError] = useState('')

  const [showImport, setShowImport] = useState(false)
  const [importData, setImportData] = useState({ key: '', name: '', document: '', url: '' })
  const [importLoading, setImportLoading] = useState(false)
  const [importError, setImportError] = useState('')

  const [testing, setTesting] = useState(null)

  const { modalProps, showConfirm, showSuccess, showError } = useModal()

  const load = useCallback(async () => {
    try {
      setError(null)
      const [catalogResponse, connectionResponse] = await Promise.all([connectorService.getCatalog(), connectorService.getConnections()])
      setCatalog(dataOf(catalogResponse) || [])
      setConnections(dataOf(connectionResponse) || [])
    } catch (err) {
      setError(getApiErrorMessage(err, 'Failed to load connectors'))
    } finally {
      setLoading(false)
    }
  }, [])

  useEffect(() => {
    load()
    connectorService.getSettings()
      .then(response => setCanChooseSecretTarget(dataOf(response)?.canChooseSecretTarget === true))
      .catch(() => setCanChooseSecretTarget(false))
  }, [load])

  // Without the permission to list secrets the names are typed by hand.
  const loadSecretNames = () => {
    secretService.getAll()
      .then(response => setSecretNames((dataOf(response) || []).map(s => s.name)))
      .catch(() => setSecretNames(null))
  }

  const definitionOf = (key) => catalog.find(c => c.definition.key === key)?.definition

  const formDefinition = definitionOf(formData.connectorKey)
  const formAuth = authOf(formDefinition, formData.auth)

  const setField = (field, value) => setFormData(prev => ({ ...prev, [field]: value }))
  const setMapField = (map, name, value) => setFormData(prev => ({ ...prev, [map]: { ...prev[map], [name]: value } }))

  const openCreate = (connectorKey = '') => {
    const definition = definitionOf(connectorKey)
    setEditing(null)
    setFormData({ ...emptyForm(), connectorKey, auth: definition?.auth?.[0]?.key || '' })
    setFormError('')
    setShowFormModal(true)
    loadSecretNames()
  }

  const openEdit = (connection) => {
    setEditing(connection)
    setFormData({
      name: connection.name,
      connectorKey: connection.connectorKey,
      description: connection.description || '',
      baseUrl: connection.baseUrl || '',
      auth: connection.auth || '',
      settings: connection.settings || {},
      secrets: connection.secrets || {},
      isEnabled: connection.isEnabled
    })
    setFormError('')
    setShowFormModal(true)
    loadSecretNames()
  }

  const validate = () => {
    if (!editing && !NAME_PATTERN.test(formData.name.trim())) return "Name may contain letters, digits, '.', '-' and '_' and must start with a letter or digit."
    if (!formDefinition) return 'Choose a connector.'
    const missingSetting = (formDefinition.settings || []).find(s => s.required && !formData.settings[s.name]?.trim())
    if (missingSetting) return `${missingSetting.label || missingSetting.name} is required.`
    const missingSecret = (formAuth?.secrets || []).find(s => s.required && !formData.secrets[s.name]?.trim())
    if (missingSecret) return `Choose the secret that holds ${missingSecret.label || missingSecret.name}.`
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

    // Only the slots of the chosen authentication are sent.
    const slots = (formAuth?.secrets || []).map(s => s.name)
    const payload = {
      description: formData.description,
      baseUrl: hasSecretUrl(formDefinition) ? null : (formData.baseUrl.trim() || null),
      auth: formData.auth || null,
      settings: Object.fromEntries(Object.entries(formData.settings).filter(([, v]) => v?.trim())),
      secrets: Object.fromEntries(Object.entries(formData.secrets).filter(([k, v]) => slots.includes(k) && v?.trim())),
      isEnabled: formData.isEnabled
    }

    try {
      const response = editing
        ? await connectorService.updateConnection(editing.id, payload)
        : await connectorService.createConnection({ name: formData.name.trim(), connectorKey: formData.connectorKey, ...payload })

      if (response?.isSuccess === false) {
        setFormError(response.messages?.map(m => m.message).join(' ') || 'Failed to save the connection.')
        return
      }

      setShowFormModal(false)
      load()
      await showSuccess(editing ? 'Connection updated' : 'Connection created')
    } catch (err) {
      setFormError(getApiErrorMessage(err, 'Failed to save the connection.'))
    } finally {
      setFormLoading(false)
    }
  }

  const handleDelete = async (connection) => {
    const confirmed = await showConfirm(
      `"${connection.name}" will be deleted permanently. Jobs that use it fail before they are sent to a worker. The secrets it names are kept.`,
      'Delete Connection', 'Delete', 'Cancel')
    if (!confirmed) return

    try {
      const response = await connectorService.deleteConnection(connection.id)
      if (response?.isSuccess === false) {
        await showError(response.messages?.[0]?.message || 'Failed to delete the connection.')
        return
      }
      load()
    } catch (err) {
      await showError(getApiErrorMessage(err, 'Failed to delete the connection.'))
    }
  }

  const handleDeleteConnector = async (definition) => {
    const confirmed = await showConfirm(`Every version of "${definition.name}" will be deleted. Jobs that use it fail.`, 'Delete Connector', 'Delete', 'Cancel')
    if (!confirmed) return

    try {
      const response = await connectorService.deleteConnector(definition.key)
      if (response?.isSuccess === false) {
        await showError(response.messages?.[0]?.message || 'Failed to delete the connector.')
        return
      }
      setBrowsing(null)
      load()
    } catch (err) {
      await showError(getApiErrorMessage(err, 'Failed to delete the connector.'))
    }
  }

  const handleFile = async (file) => {
    if (!file) return
    if (file.size > 5 * 1024 * 1024) {
      setImportError('The document is larger than 5 MB.')
      return
    }
    setImportData(prev => ({ ...prev, document: '', url: '' }))
    const text = await file.text()
    setImportData(prev => ({ ...prev, document: text }))
  }

  const handleImport = async () => {
    if (!KEY_PATTERN.test(importData.key.trim())) {
      setImportError("The key may contain lower case letters, digits, '.', '-' and '_'.")
      return
    }
    if (!importData.document && !importData.url.trim()) {
      setImportError('Choose a file or give the address of the document.')
      return
    }

    setImportLoading(true)
    setImportError('')

    try {
      const response = await connectorService.importConnector({
        key: importData.key.trim(),
        name: importData.name.trim() || null,
        document: importData.document || null,
        url: importData.document ? null : importData.url.trim()
      })

      if (response?.isSuccess === false) {
        setImportError(response.messages?.map(m => m.message).join(' ') || 'The document could not be imported.')
        return
      }

      setShowImport(false)
      load()
      await showSuccess(`Imported as version ${dataOf(response)}.`)
    } catch (err) {
      setImportError(getApiErrorMessage(err, 'The document could not be imported.'))
    } finally {
      setImportLoading(false)
    }
  }

  if (loading) return <SkeletonTable rows={8} columns={5} />
  if (error) return <div className="error">{error}</div>

  const secretOptions = (current) => (secretNames && current && !secretNames.includes(current) ? [current, ...secretNames] : secretNames)

  return (
    <div className="page role-list secret-list ai-connection-list connector-list">
      <Modal {...modalProps} />

      <div className="page-header">
        <h1>
          <Icon name="extension" size={28} />
          <span>Connectors</span>
          <span>({catalog.length})</span>
        </h1>
        {canChooseSecretTarget && (
          <div className="connector-header-actions">
            <button className="create-btn is-secondary" onClick={() => { setImportData({ key: '', name: '', document: '', url: '' }); setImportError(''); setShowImport(true) }}>
              <Icon name="upload_file" size={18} />
              <span>Import OpenAPI</span>
            </button>
            <button className="create-btn" onClick={() => openCreate()}>
              <Icon name="add" size={18} />
              <span>Create Connection</span>
            </button>
          </div>
        )}
      </div>

      <div className="secret-banner">
        <Icon name="info" size={20} />
        <span>
          Actions of a connector run on the HTTP worker. A connection says where requests go and which secrets of this project they send;
          a job uses it with <code>{'{"connector": {"connection": "name", "action": "…"}, "input": {…}}'}</code> in its job data.
        </span>
      </div>

      <h2 className="connector-section-title">Connections</h2>

      {connections.length === 0 ? (
        <div className="empty-state-card">
          <div className="empty-icon"><Icon name="cable" size={64} /></div>
          <h3>No Connections Yet</h3>
          <p>Store the credentials on the Secrets page, then create a connection of one of the connectors below.</p>
        </div>
      ) : (
        <div className="mv-table-card">
          <div className="mv-table-scroll">
            <table className="mv-table">
              <thead>
                <tr>
                  <th>Connection</th>
                  <th>Connector</th>
                  <th>Address</th>
                  <th>Secrets</th>
                  <th className="mv-table-actions">Actions</th>
                </tr>
              </thead>
              <tbody>
                {connections.map(connection => {
                  const definition = definitionOf(connection.connectorKey)
                  return (
                    <tr key={connection.id} className="mv-table-row is-clickable" onClick={() => openEdit(connection)}>
                      <td>
                        <span className="mv-table-primary">{connection.name}</span>
                        {connection.description && <span className="mv-table-muted">{connection.description}</span>}
                        {!connection.isEnabled && <span className="mv-table-muted ai-connection-disabled">Disabled</span>}
                      </td>
                      <td>
                        {definition?.name || connection.connectorKey}
                        {connection.auth && <span className="mv-table-muted">{authOf(definition, connection.auth)?.label || connection.auth}</span>}
                      </td>
                      <td>{hasSecretUrl(definition) ? <span className="mv-table-muted">In a secret</span> : (connection.baseUrl || definition?.baseUrl || '—')}</td>
                      <td>{Object.values(connection.secrets || {}).join(', ') || '—'}</td>
                      <td className="mv-table-actions">
                        <TableActions>
                          <ActionButton intent="primary" icon="play_arrow" title="Test an action (sends the request through the HTTP worker)" onClick={() => setTesting(connection)} disabled={!definition} />
                          <ActionButton intent="edit" icon="edit" title="Edit" onClick={() => openEdit(connection)} />
                          <ActionButton intent="danger" icon="delete" title="Delete" onClick={() => handleDelete(connection)} />
                        </TableActions>
                      </td>
                    </tr>
                  )
                })}
              </tbody>
            </table>
          </div>
          <TableFooter totalCount={connections.length} noun="connections" />
        </div>
      )}

      <h2 className="connector-section-title">Catalog</h2>

      <div className="connector-grid">
        {catalog.map(({ definition, isBuiltIn, versions }) => (
          <button key={definition.key} type="button" className="connector-card" onClick={() => setBrowsing({ definition, isBuiltIn, versions })}>
            <div className="connector-card-head">
              <Icon name={definition.icon || 'api'} size={22} />
              <span className="connector-card-name">{definition.name}</span>
              <span className="connector-badge">{isBuiltIn ? 'Built in' : `v${definition.version}`}</span>
            </div>
            {definition.description && <p className="connector-card-description">{definition.description}</p>}
            <span className="connector-card-meta">{definition.actions.length} action{definition.actions.length === 1 ? '' : 's'}</span>
          </button>
        ))}
      </div>

      {browsing && (
        <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) setBrowsing(null) }}>
          <div className="form-modal connector-browse-modal">
            <div className="form-modal-header">
              <h2>{browsing.definition.name} <span className="connector-badge">v{browsing.definition.version}</span></h2>
              <button className="modal-close-btn" onClick={() => setBrowsing(null)}><Icon name="close" size={20} /></button>
            </div>
            <div className="form-modal-body">
              {browsing.definition.description && <p className="field-hint">{browsing.definition.description}</p>}
              <p className="field-hint">
                Key <code>{browsing.definition.key}</code>
                {browsing.definition.baseUrl && !hasSecretUrl(browsing.definition) && <> · <code>{browsing.definition.baseUrl}</code></>}
                {!browsing.isBuiltIn && browsing.versions?.length > 1 && <> · versions {browsing.versions.join(', ')}</>}
              </p>
              {browsing.definition.actions.map(action => (
                <details key={action.name} className="connector-action">
                  <summary>
                    <span className="connector-method">{action.request?.method}</span>
                    <span className="mv-table-primary">{action.title || action.name}</span>
                    <code>{action.name}</code>
                  </summary>
                  {action.description && <p className="field-hint">{action.description}</p>}
                  <span className="connector-schema-label">Input</span>
                  <JsonView data={action.inputSchema} />
                  {action.outputSchema && (
                    <>
                      <span className="connector-schema-label">Output</span>
                      <JsonView data={action.outputSchema} />
                    </>
                  )}
                </details>
              ))}
            </div>
            <div className="form-modal-footer">
              {!browsing.isBuiltIn && canChooseSecretTarget && (
                <button className="btn-cancel connector-danger" onClick={() => handleDeleteConnector(browsing.definition)}>Delete connector</button>
              )}
              <button className="btn-cancel" onClick={() => setBrowsing(null)}>Close</button>
              {canChooseSecretTarget && (
                <button className="btn-submit" onClick={() => { const key = browsing.definition.key; setBrowsing(null); openCreate(key) }}>Create Connection</button>
              )}
            </div>
          </div>
        </div>
      )}

      {showFormModal && (
        <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) setShowFormModal(false) }}>
          <div className="form-modal ai-connection-form-modal">
            <div className="form-modal-header">
              <h2>{editing ? 'Edit Connection' : 'Create Connection'}</h2>
              <button className="modal-close-btn" onClick={() => setShowFormModal(false)}><Icon name="close" size={20} /></button>
            </div>

            <div className="form-modal-body">
              {formError && <div className="form-error"><Icon name="error" size={16} /><span>{formError}</span></div>}

              <div className="ai-connection-row">
                <div className="form-group">
                  <label htmlFor="connName">Name {!editing && '*'}</label>
                  <input id="connName" type="text" className="form-input" value={formData.name} onChange={(e) => setField('name', e.target.value)}
                    placeholder="e.g. team-slack" disabled={!!editing} autoComplete="off" spellCheck={false} />
                  <span className="field-hint">{editing ? 'The name cannot change, since jobs refer to it.' : 'Jobs use it by this name.'}</span>
                </div>
                <div className="form-group">
                  <label htmlFor="connConnector">Connector *</label>
                  <Select id="connConnector" className="form-input" value={formData.connectorKey} disabled={!!editing}
                    onChange={(e) => { const definition = definitionOf(e.target.value); setFormData(prev => ({ ...prev, connectorKey: e.target.value, auth: definition?.auth?.[0]?.key || '', settings: {}, secrets: {} })) }}>
                    <option value="">Choose a connector</option>
                    {catalog.map(({ definition }) => <option key={definition.key} value={definition.key}>{definition.name}</option>)}
                  </Select>
                </div>
              </div>

              <div className="form-group">
                <label htmlFor="connDescription">Description</label>
                <input id="connDescription" type="text" className="form-input" value={formData.description} onChange={(e) => setField('description', e.target.value)} placeholder="What is this connection for?" />
              </div>

              {formDefinition && canChooseSecretTarget && (
                <>
                  {!hasSecretUrl(formDefinition) && (
                    <div className="form-group">
                      <label htmlFor="connBaseUrl">Base URL {!formDefinition.baseUrl && '*'}</label>
                      <input id="connBaseUrl" type="text" className="form-input" value={formData.baseUrl} onChange={(e) => setField('baseUrl', e.target.value)}
                        placeholder={formDefinition.baseUrl || 'https://…'} autoComplete="off" spellCheck={false} />
                      <span className="field-hint">The secrets of the connection are sent to this address. Redirects are not followed.</span>
                    </div>
                  )}

                  {formDefinition.auth?.length > 1 && (
                    <div className="form-group">
                      <label htmlFor="connAuth">Authentication</label>
                      <Select id="connAuth" className="form-input" value={formData.auth} onChange={(e) => setField('auth', e.target.value)}>
                        {formDefinition.auth.map(a => <option key={a.key} value={a.key}>{a.label || a.key}</option>)}
                      </Select>
                    </div>
                  )}

                  {(formDefinition.settings || []).map(setting => (
                    <div className="form-group" key={setting.name}>
                      <label htmlFor={`setting-${setting.name}`}>{setting.label || setting.name} {setting.required && '*'}</label>
                      <input id={`setting-${setting.name}`} type="text" className="form-input" value={formData.settings[setting.name] || ''}
                        onChange={(e) => setMapField('settings', setting.name, e.target.value)} placeholder={setting.default || ''} autoComplete="off" spellCheck={false} />
                      {setting.description && <span className="field-hint">{setting.description}</span>}
                    </div>
                  ))}

                  {(formAuth?.secrets || []).map(slot => (
                    <div className="form-group" key={slot.name}>
                      <label htmlFor={`secret-${slot.name}`}>{slot.label || slot.name} {slot.required && '*'}</label>
                      {secretOptions(formData.secrets[slot.name]) ? (
                        <Select id={`secret-${slot.name}`} className="form-input" value={formData.secrets[slot.name] || ''} onChange={(e) => setMapField('secrets', slot.name, e.target.value)}>
                          <option value="">Choose a secret</option>
                          {secretOptions(formData.secrets[slot.name]).map(name => <option key={name} value={name}>{name}</option>)}
                        </Select>
                      ) : (
                        <input id={`secret-${slot.name}`} type="text" className="form-input" value={formData.secrets[slot.name] || ''}
                          onChange={(e) => setMapField('secrets', slot.name, e.target.value)} placeholder="Name of the secret" autoComplete="off" spellCheck={false} />
                      )}
                      <span className="field-hint">{slot.description || 'The name of a secret of this project, not the value itself.'}</span>
                    </div>
                  ))}
                </>
              )}

              {!canChooseSecretTarget && (
                <span className="field-hint">Changing the address, authentication, settings or secrets needs the <code>SecretManagement.Update</code> permission.</span>
              )}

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

      {showImport && (
        <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) setShowImport(false) }}>
          <div className="form-modal ai-connection-form-modal">
            <div className="form-modal-header">
              <h2>Import OpenAPI</h2>
              <button className="modal-close-btn" onClick={() => setShowImport(false)}><Icon name="close" size={20} /></button>
            </div>
            <div className="form-modal-body">
              {importError && <div className="form-error"><Icon name="error" size={16} /><span>{importError}</span></div>}
              <div className="ai-connection-row">
                <div className="form-group">
                  <label htmlFor="importKey">Key *</label>
                  <input id="importKey" type="text" className="form-input" value={importData.key} onChange={(e) => setImportData(prev => ({ ...prev, key: e.target.value }))} placeholder="e.g. billing" autoComplete="off" spellCheck={false} />
                  <span className="field-hint">An import under a key that exists adds a version.</span>
                </div>
                <div className="form-group">
                  <label htmlFor="importName">Name</label>
                  <input id="importName" type="text" className="form-input" value={importData.name} onChange={(e) => setImportData(prev => ({ ...prev, name: e.target.value }))} placeholder="The title of the document" />
                </div>
              </div>
              <div className="form-group">
                <label htmlFor="importFile">OpenAPI 3 document (JSON or YAML, up to 5 MB)</label>
                <input id="importFile" type="file" accept=".json,.yaml,.yml,application/json,application/yaml" className="form-input" onChange={(e) => handleFile(e.target.files?.[0])} />
              </div>
              <div className="form-group">
                <label htmlFor="importUrl">Or its address</label>
                <input id="importUrl" type="text" className="form-input" value={importData.url} disabled={!!importData.document}
                  onChange={(e) => setImportData(prev => ({ ...prev, url: e.target.value }))} placeholder="https://…/openapi.yaml" autoComplete="off" spellCheck={false} />
                <span className="field-hint">Only public addresses are read, and redirects are not followed. References must point into the document.</span>
              </div>
            </div>
            <div className="form-modal-footer">
              <button className="btn-cancel" onClick={() => setShowImport(false)}>Cancel</button>
              <button className="btn-submit" onClick={handleImport} disabled={importLoading}>{importLoading ? 'Importing...' : 'Import'}</button>
            </div>
          </div>
        </div>
      )}

      {testing && <ActionTester connection={testing} definition={definitionOf(testing.connectorKey)} onClose={() => setTesting(null)} />}
    </div>
  )
}

/**
 * Runs one action of a connection through the HTTP worker and follows the occurrence until it ends.
 */
function ActionTester({ connection, definition, onClose }) {
  const [actionName, setActionName] = useState(definition.actions[0]?.name || '')
  const action = definition.actions.find(a => a.name === actionName)
  const [inputText, setInputText] = useState(JSON.stringify(sampleInput(action?.inputSchema), null, 2))
  const [running, setRunning] = useState(false)
  const [problem, setProblem] = useState('')
  const [occurrence, setOccurrence] = useState(null)
  const timer = useRef(null)

  useEffect(() => () => clearTimeout(timer.current), [])

  const chooseAction = (name) => {
    setActionName(name)
    setInputText(JSON.stringify(sampleInput(definition.actions.find(a => a.name === name)?.inputSchema), null, 2))
    setOccurrence(null)
    setProblem('')
  }

  const parsedInput = () => {
    try {
      const value = JSON.parse(inputText || '{}')
      return value && typeof value === 'object' && !Array.isArray(value) ? value : null
    } catch {
      return null
    }
  }

  const follow = (id, attempt = 0) => {
    occurrenceService.getById(id).then(response => {
      const data = dataOf(response)
      setOccurrence(data)
      if (!FINAL_STATUSES.includes(data?.status) && attempt < 60) timer.current = setTimeout(() => follow(id, attempt + 1), 2000)
      else setRunning(false)
    }).catch(() => setRunning(false))
  }

  const run = async () => {
    const input = parsedInput()
    if (!input) {
      setProblem('The input must be a JSON object.')
      return
    }

    setProblem('')
    setOccurrence(null)
    setRunning(true)

    try {
      const response = await connectorService.testAction(connection.id, actionName, input)
      if (response?.isSuccess === false) {
        setProblem(response.messages?.map(m => m.message).join(' ') || 'The action could not be run.')
        setRunning(false)
        return
      }
      follow(dataOf(response))
    } catch (err) {
      setProblem(getApiErrorMessage(err, 'The action could not be run.'))
      setRunning(false)
    }
  }

  const status = occurrence ? statusOf(occurrence.status) : null
  const input = parsedInput()

  return (
    <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) onClose() }}>
      <div className="form-modal connector-browse-modal">
        <div className="form-modal-header">
          <h2>Test {connection.name}</h2>
          <button className="modal-close-btn" onClick={onClose}><Icon name="close" size={20} /></button>
        </div>
        <div className="form-modal-body">
          {problem && <div className="form-error"><Icon name="error" size={16} /><span>{problem}</span></div>}

          <div className="form-group">
            <label htmlFor="testAction">Action</label>
            <Select id="testAction" className="form-input" value={actionName} onChange={(e) => chooseAction(e.target.value)}>
              {definition.actions.map(a => <option key={a.name} value={a.name}>{a.title || a.name}</option>)}
            </Select>
            {action?.description && <span className="field-hint">{action.description}</span>}
          </div>

          <JsonEditor label="Input" name="testInput" value={inputText} rows={8} onChange={(e) => setInputText(e.target.value)}
            hint="Checked against the input schema of the action. Secret references are not accepted here." />

          {action && (
            <details className="connector-action">
              <summary><span className="connector-schema-label">Input schema</span></summary>
              <JsonView data={action.inputSchema} />
            </details>
          )}

          {input && (
            <details className="connector-action">
              <summary><span className="connector-schema-label">Job data for this call</span></summary>
              <JsonView data={jobDataFor(connection.name, actionName, definition.version, input)} />
            </details>
          )}

          {occurrence && (
            <div className="connector-test-result">
              <div className="connector-test-status">
                <span className={`mv-status tone-${status.tone}`}><Icon name={status.icon} size={16} /> {status.label}</span>
                <Link to={`/occurrences/${occurrence.id}`}>Open the occurrence</Link>
              </div>
              {occurrence.exception && <pre className="connector-test-error">{occurrence.exception}</pre>}
              {occurrence.result && <JsonView data={occurrence.result} />}
            </div>
          )}
        </div>
        <div className="form-modal-footer">
          <span className="field-hint connector-test-note">The request is sent by the HTTP worker, as an occurrence of the job “Connector tests”.</span>
          <button className="btn-cancel" onClick={onClose}>Close</button>
          <button className="btn-submit" onClick={run} disabled={running || !actionName}>{running ? 'Running...' : 'Run'}</button>
        </div>
      </div>
    </div>
  )
}

export default ConnectorList
