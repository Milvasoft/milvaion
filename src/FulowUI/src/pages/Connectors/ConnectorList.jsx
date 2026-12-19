import { useState, useEffect, useCallback, useRef } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { useTranslation, Trans } from 'react-i18next'
import { t as translate } from '../../i18n'
import connectorService from '../../services/connectorService'
import secretService from '../../services/secretService'
import SecretPicker from '../../components/SecretPicker'
import occurrenceService from '../../services/occurrenceService'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import Modal from '../../components/Modal'
import Select from '../../components/Select'
import JsonEditor from '../../components/JsonEditor'
import JsonView from '../../components/JsonView'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { statusOf } from '../../utils/occurrenceStatus'
import AuditInfoCard from '../../components/AuditInfoCard'
import TableActions, { ActionButton } from '../../components/TableActions'
import { TableFooter } from '../../components/TableParts'
import { authOf, hasSecretUrl, isSignIn, jobDataFor, providerName, sampleInput, signInResultOf, withoutSignInResult } from './connectorModel'
// Shared list-page styling (header, table, form modal) lives in RoleList.css, scoped under .role-list.
import '../UserManagement/RoleList.css'
import '../Secrets/SecretList.css'
import '../AiConnections/AiConnectionList.css'
import './ConnectorList.css'
import { PageHeader } from '../Settings/SettingsHubParts'
import { userCan } from '../../utils/permissions'
import FilePicker from '../../components/FilePicker'

const NAME_PATTERN = /^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$/
const KEY_PATTERN = /^[a-z0-9][a-z0-9._-]{0,99}$/
const FINAL_STATUSES = [2, 3, 4, 5, 7]

const emptyForm = () => ({ name: '', connectorKey: '', description: '', baseUrl: '', auth: '', settings: {}, secrets: {}, isEnabled: true })

const dataOf = (response) => response?.data?.data ?? response?.data ?? response

function ConnectorList() {
  const { t } = useTranslation('connectors')
  const [catalog, setCatalog] = useState([])
  const [connections, setConnections] = useState([])
  const [secretNames, setSecretNames] = useState(null)
  const [canChooseSecretTarget, setCanChooseSecretTarget] = useState(false)
  const [oauth, setOAuth] = useState({ providers: [], callbackUrl: null })
  const [signingIn, setSigningIn] = useState(null)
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
      setError(getApiErrorMessage(err, translate('connectors:loadFailed')))
    } finally {
      setLoading(false)
    }
  }, [])

  useEffect(() => {
    load()
    connectorService.getSettings()
      .then(response => {
        const settings = dataOf(response)
        setCanChooseSecretTarget(settings?.canChooseSecretTarget === true)
        setOAuth({ providers: settings?.oAuthProviders || settings?.oauthProviders || [], callbackUrl: settings?.oAuthCallbackUrl || settings?.oauthCallbackUrl || null })
      })
      .catch(() => setCanChooseSecretTarget(false))
  }, [load])

  // Back from a provider's sign-in page: say how it went, once.
  useEffect(() => {
    const result = signInResultOf(window.location.search)
    if (!result) return
    window.history.replaceState(null, '', window.location.pathname + withoutSignInResult(window.location.search) + window.location.hash)
    if (result.connected) showSuccess(t('signIn.connected', { name: result.text }))
    else showError(t('signIn.failed', { message: result.text }))
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  const hasClient = (auth) => oauth.providers.includes(String(auth?.provider || '').toLowerCase())

  // Opens the provider's sign-in page; it sends the user back here.
  const startSignIn = async (connectionId, auth) => {
    setSigningIn(connectionId)
    try {
      const response = await connectorService.startSignIn(connectionId, auth.key, window.location.origin + window.location.pathname)
      const url = dataOf(response)
      if (response?.isSuccess === false || typeof url !== 'string') {
        await showError(response?.messages?.map(m => m.message).join(' ') || t('signIn.startFailed'))
        return
      }
      window.location.assign(url)
    } catch (err) {
      await showError(getApiErrorMessage(err, t('signIn.startFailed')))
    } finally {
      setSigningIn(null)
    }
  }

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

  // ?edit=<id> (a link from the command palette) opens that connection's form once the list is there,
  // for a user who may change it; the address then drops it, so a refresh shows the list.
  const [searchParams, setSearchParams] = useSearchParams()
  const wantedId = searchParams.get('edit')

  useEffect(() => {
    if (!wantedId || loading) return
    const wanted = connections.find(connection => String(connection.id) === wantedId)
    if (wanted && userCan('ConnectorManagement.Update')) openEdit(wanted)
    setSearchParams(previous => {
      const next = new URLSearchParams(previous)
      next.delete('edit')
      return next
    }, { replace: true })
    // eslint-disable-next-line react-hooks/exhaustive-deps -- openEdit only sets state
  }, [wantedId, loading, connections, setSearchParams])

  const validate = () => {
    if (!editing && !NAME_PATTERN.test(formData.name.trim())) return t('form.errors.namePattern')
    if (!formDefinition) return t('form.errors.chooseConnector')
    const missingSetting = (formDefinition.settings || []).find(s => s.required && !formData.settings[s.name]?.trim())
    if (missingSetting) return t('form.errors.settingRequired', { field: missingSetting.label || missingSetting.name })
    const missingSecret = (formAuth?.secrets || []).find(s => s.required && !formData.secrets[s.name]?.trim())
    if (missingSecret) return t('form.errors.secretRequired', { field: missingSecret.label || missingSecret.name })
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
        setFormError(response.messages?.map(m => m.message).join(' ') || t('form.errors.saveFailed'))
        return
      }

      reportToTour('connection saved')
      setShowFormModal(false)

      // A new sign-in connection goes straight to the provider.
      const savedId = editing ? editing.id : dataOf(response)
      if (isSignIn(formAuth) && hasClient(formAuth) && typeof savedId === 'string' && (!editing || !editing.accountName || editing.auth !== formData.auth)) {
        await startSignIn(savedId, formAuth)
        return
      }

      load()
      await showSuccess(editing ? t('form.updated') : t('form.created'))
    } catch (err) {
      setFormError(getApiErrorMessage(err, t('form.errors.saveFailed')))
    } finally {
      setFormLoading(false)
    }
  }

  const handleDelete = async (connection) => {
    const confirmed = await showConfirm(
      t('deleteConnection.confirm', { name: connection.name }),
      t('deleteConnection.title'), t('common:actions.delete'), t('common:actions.cancel'))
    if (!confirmed) return

    try {
      const response = await connectorService.deleteConnection(connection.id)
      if (response?.isSuccess === false) {
        await showError(response.messages?.[0]?.message || t('deleteConnection.failed'))
        return
      }
      reportToTour('connection deleted')
      load()
    } catch (err) {
      await showError(getApiErrorMessage(err, t('deleteConnection.failed')))
    }
  }

  const handleDeleteConnector = async (definition) => {
    const confirmed = await showConfirm(t('deleteConnector.confirm', { name: definition.name }), t('deleteConnector.title'), t('common:actions.delete'), t('common:actions.cancel'))
    if (!confirmed) return

    try {
      const response = await connectorService.deleteConnector(definition.key)
      if (response?.isSuccess === false) {
        await showError(response.messages?.[0]?.message || t('deleteConnector.failed'))
        return
      }
      reportToTour('connector deleted')
      setBrowsing(null)
      load()
    } catch (err) {
      await showError(getApiErrorMessage(err, t('deleteConnector.failed')))
    }
  }

  const handleFile = async (file) => {
    if (!file) return
    if (file.size > 5 * 1024 * 1024) {
      setImportError(t('import.errors.tooLarge'))
      return
    }
    setImportData(prev => ({ ...prev, document: '', url: '' }))
    const text = await file.text()
    setImportData(prev => ({ ...prev, document: text }))
  }

  const handleImport = async () => {
    if (!KEY_PATTERN.test(importData.key.trim())) {
      setImportError(t('import.errors.keyPattern'))
      return
    }
    if (!importData.document && !importData.url.trim()) {
      setImportError(t('import.errors.noSource'))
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
        setImportError(response.messages?.map(m => m.message).join(' ') || t('import.errors.failed'))
        return
      }

      reportToTour('connector imported')
      setShowImport(false)
      load()
      await showSuccess(t('import.success', { version: dataOf(response) }))
    } catch (err) {
      setImportError(getApiErrorMessage(err, t('import.errors.failed')))
    } finally {
      setImportLoading(false)
    }
  }

  if (loading) return <SkeletonTable rows={8} columns={5} />
  if (error) return <div className="error">{error}</div>


  return (
    <div className="page role-list secret-list ai-connection-list connector-list">
      <Modal {...modalProps} />

      <PageHeader icon="extension" title={t('title')} count={catalog.length}>
        {canChooseSecretTarget && (
          <div className="connector-header-actions">
            <button className="create-btn is-secondary" data-tour="connectors.import" onClick={() => { setImportData({ key: '', name: '', document: '', url: '' }); setImportError(''); setShowImport(true) }}>
              <Icon name="upload_file" size={18} />
              <span>{t('import.title')}</span>
            </button>
            <button className="create-btn" onClick={() => openCreate()} data-tour="connectors.connect">
              <Icon name="add" size={18} />
              <span>{t('createConnection')}</span>
            </button>
          </div>
        )}
      </PageHeader>

      <div className="secret-banner">
        <Icon name="info" size={20} />
        <span>
          <Trans
            t={t}
            i18nKey="infoBanner"
            values={{ example: '{"connector": {"connection": "name", "action": "…"}, "input": {…}}' }}
            components={{ code: <code /> }}
          />
        </span>
      </div>

      <h2 className="connector-section-title">{t('connections.title')}</h2>

      {connections.length === 0 ? (
        <div className="empty-state-card">
          <div className="empty-icon"><Icon name="cable" size={64} /></div>
          <h3>{t('connections.empty.title')}</h3>
          <p>{t('connections.empty.text')}</p>
        </div>
      ) : (
        <div className="mv-table-card">
          <div className="mv-table-scroll">
            <table className="mv-table">
              <thead>
                <tr>
                  <th>{t('connections.columns.connection')}</th>
                  <th>{t('connections.columns.connector')}</th>
                  <th>{t('connections.columns.address')}</th>
                  <th>{t('connections.columns.secrets')}</th>
                  <th className="mv-table-actions">{t('common:fields.actions')}</th>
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
                        {!connection.isEnabled && <span className="mv-table-muted ai-connection-disabled">{t('common:values.disabled')}</span>}
                      </td>
                      <td>
                        {definition?.name || connection.connectorKey}
                        {connection.auth && <span className="mv-table-muted">{authOf(definition, connection.auth)?.label || connection.auth}</span>}
                      </td>
                      <td>{hasSecretUrl(definition) ? <span className="mv-table-muted">{t('connections.inSecret')}</span> : (connection.baseUrl || definition?.baseUrl || '—')}</td>
                      <td>
                        {isSignIn(authOf(definition, connection.auth)) ? (
                          connection.signInError ? <span className="connector-signin is-error" title={connection.signInError}><Icon name="error" size={14} /> {t('signIn.needed')}</span>
                            : Object.keys(connection.secrets || {}).length > 0 ? <span className="connector-signin is-ok"><Icon name="check_circle" size={14} /> {connection.accountName || t('signIn.signedIn')}</span>
                              : <span className="mv-table-muted">{t('signIn.notSignedIn')}</span>
                        ) : (Object.values(connection.secrets || {}).join(', ') || '—')}
                      </td>
                      <td className="mv-table-actions">
                        <TableActions>
                          {isSignIn(authOf(definition, connection.auth)) && (
                            <ActionButton icon="login" data-tour="connectors.sign-in-row" title={t('signIn.button', { provider: providerName(authOf(definition, connection.auth).provider) })}
                              onClick={() => startSignIn(connection.id, authOf(definition, connection.auth))}
                              disabled={!hasClient(authOf(definition, connection.auth)) || !canChooseSecretTarget || signingIn === connection.id} />
                          )}
                          <ActionButton intent="primary" icon="play_arrow" title={t('connections.testAction')} data-tour="connectors.test" onClick={() => setTesting(connection)} disabled={!definition} />
                          <ActionButton intent="edit" icon="edit" title={t('common:actions.edit')} data-tour="connectors.edit" onClick={() => openEdit(connection)} />
                          <ActionButton intent="danger" icon="delete" title={t('common:actions.delete')} onClick={() => handleDelete(connection)} />
                        </TableActions>
                      </td>
                    </tr>
                  )
                })}
              </tbody>
            </table>
          </div>
          <TableFooter totalCount={connections.length} noun={t('connections.noun', { count: connections.length })} />
        </div>
      )}

      <h2 className="connector-section-title">{t('catalog.title')}</h2>

      <div className="connector-grid">
        {catalog.map(({ definition, isBuiltIn, versions }) => (
          <button key={definition.key} type="button" className="connector-card" data-tour="connectors.open" onClick={() => setBrowsing({ definition, isBuiltIn, versions })}>
            <div className="connector-card-head">
              <Icon name={definition.icon || 'api'} size={22} />
              <span className="connector-card-name">{definition.name}</span>
              <span className="connector-badge">{isBuiltIn ? t('catalog.builtIn') : `v${definition.version}`}</span>
            </div>
            {definition.description && <p className="connector-card-description">{definition.description}</p>}
            <span className="connector-card-meta">{t('catalog.actions', { count: definition.actions.length })}</span>
          </button>
        ))}
      </div>

      {browsing && (
        <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) setBrowsing(null) }}>
          <div className="form-modal connector-browse-modal" role="dialog" aria-modal="true" aria-label={browsing.definition.name}>
            <div className="form-modal-header">
              <h2>{browsing.definition.name} <span className="connector-badge">v{browsing.definition.version}</span></h2>
              <button className="modal-close-btn" onClick={() => setBrowsing(null)} aria-label={t('common:actions.close')}><Icon name="close" size={20} /></button>
            </div>
            <div className="form-modal-body">
              {browsing.definition.description && <p className="field-hint">{browsing.definition.description}</p>}
              <p className="field-hint">
                {t('catalog.key')} <code>{browsing.definition.key}</code>
                {browsing.definition.baseUrl && !hasSecretUrl(browsing.definition) && <> · <code>{browsing.definition.baseUrl}</code></>}
                {!browsing.isBuiltIn && browsing.versions?.length > 1 && <> · {t('catalog.versions', { versions: browsing.versions.join(', ') })}</>}
              </p>
              {browsing.definition.actions.map(action => (
                <details key={action.name} className="connector-action">
                  <summary>
                    <span className="connector-method">{action.request?.method}</span>
                    <span className="mv-table-primary">{action.title || action.name}</span>
                    <code>{action.name}</code>
                  </summary>
                  {action.description && <p className="field-hint">{action.description}</p>}
                  <span className="connector-schema-label">{t('catalog.input')}</span>
                  <JsonView data={action.inputSchema} />
                  {action.outputSchema && (
                    <>
                      <span className="connector-schema-label">{t('catalog.output')}</span>
                      <JsonView data={action.outputSchema} />
                    </>
                  )}
                </details>
              ))}
            </div>
            <div className="form-modal-footer">
              {!browsing.isBuiltIn && canChooseSecretTarget && (
                <button className="btn-cancel connector-danger" data-tour="connectors.delete-connector" onClick={() => handleDeleteConnector(browsing.definition)}>{t('deleteConnector.action')}</button>
              )}
              <button className="btn-cancel" onClick={() => setBrowsing(null)}>{t('common:actions.close')}</button>
              {canChooseSecretTarget && (
                <button className="btn-submit" data-tour="connectors.connect-this" onClick={() => { const key = browsing.definition.key; setBrowsing(null); openCreate(key) }}>{t('createConnection')}</button>
              )}
            </div>
          </div>
        </div>
      )}

      {showFormModal && (
        <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) setShowFormModal(false) }}>
          <div className="form-modal ai-connection-form-modal" role="dialog" aria-modal="true" aria-label={editing ? t('form.editTitle') : t('createConnection')}>
            <div className="form-modal-header">
              <h2>{editing ? t('form.editTitle') : t('createConnection')}</h2>
              <button className="modal-close-btn" onClick={() => setShowFormModal(false)} aria-label={t('common:actions.close')}><Icon name="close" size={20} /></button>
            </div>

            <div className="form-modal-body" data-tour-scope="connectors.form">
              {formError && <div className="form-error" role="alert"><Icon name="error" size={16} /><span>{formError}</span></div>}

              <div className="ai-connection-row">
                <div className="form-group">
                  <label htmlFor="connName"><InfoTip text={editing ? t('form.nameLocked') : t('form.nameHint')} />{t('common:fields.name')} {!editing && '*'}</label>
                  <input id="connName" type="text" className="form-input" value={formData.name} onChange={(e) => setField('name', e.target.value)}
                    placeholder={t('form.namePlaceholder')} disabled={!!editing} autoComplete="off" spellCheck={false} />
                </div>
                <div className="form-group">
                  <label htmlFor="connConnector">{t('connections.columns.connector')} *</label>
                  <Select id="connConnector" className="form-input" value={formData.connectorKey} disabled={!!editing}
                    onChange={(e) => { const definition = definitionOf(e.target.value); setFormData(prev => ({ ...prev, connectorKey: e.target.value, auth: definition?.auth?.[0]?.key || '', settings: {}, secrets: {} })) }}>
                    <option value="">{t('form.chooseConnector')}</option>
                    {catalog.map(({ definition }) => <option key={definition.key} value={definition.key}>{definition.name}</option>)}
                  </Select>
                </div>
              </div>

              <div className="form-group">
                <label htmlFor="connDescription">{t('common:fields.description')}</label>
                <input id="connDescription" type="text" className="form-input" value={formData.description} onChange={(e) => setField('description', e.target.value)} placeholder={t('form.descriptionPlaceholder')} />
              </div>

              {formDefinition && canChooseSecretTarget && (
                <>
                  {!hasSecretUrl(formDefinition) && (
                    <div className="form-group">
                      <label htmlFor="connBaseUrl"><InfoTip text={t('form.baseUrlHint')} />{t('form.baseUrl')} {!formDefinition.baseUrl && '*'}</label>
                      <input id="connBaseUrl" type="text" className="form-input" value={formData.baseUrl} onChange={(e) => setField('baseUrl', e.target.value)}
                        placeholder={formDefinition.baseUrl || 'https://…'} autoComplete="off" spellCheck={false} />
                    </div>
                  )}

                  {formDefinition.auth?.length > 1 && (
                    <div className="form-group">
                      <label htmlFor="connAuth">{t('form.authentication')}</label>
                      <Select id="connAuth" className="form-input" value={formData.auth} onChange={(e) => setField('auth', e.target.value)}>
                        {formDefinition.auth.map(a => <option key={a.key} value={a.key}>{a.label || a.key}</option>)}
                      </Select>
                    </div>
                  )}

                  {(formDefinition.settings || []).map(setting => (
                    <div className="form-group" key={setting.name}>
                      <label htmlFor={`setting-${setting.name}`}>{setting.description && <InfoTip text={setting.description} />}{setting.label || setting.name} {setting.required && '*'}</label>
                      <input id={`setting-${setting.name}`} type="text" className="form-input" value={formData.settings[setting.name] || ''}
                        onChange={(e) => setMapField('settings', setting.name, e.target.value)} placeholder={setting.default || ''} autoComplete="off" spellCheck={false} />
                    </div>
                  ))}

                  {isSignIn(formAuth) && (
                    <div className="form-group connector-signin-box">
                      <label>{formAuth.label || t('signIn.title')}</label>
                      {editing && editing.auth === formData.auth && Object.keys(editing.secrets || {}).length > 0 ? (
                        <span className={`connector-signin ${editing.signInError ? 'is-error' : 'is-ok'}`}>
                          <Icon name={editing.signInError ? 'error' : 'check_circle'} size={14} />
                          {' '}{editing.signInError || (editing.accountName ? t('signIn.signedInAs', { account: editing.accountName }) : t('signIn.signedIn'))}
                        </span>
                      ) : <span className="mv-table-muted">{t('signIn.notSignedIn')}</span>}
                      {!hasClient(formAuth) ? (
                        <span className="field-hint">{t('signIn.noClient', { provider: formAuth.provider })}</span>
                      ) : editing ? (
                        <button type="button" className="btn btn-secondary connector-signin-button" data-tour="connectors.sign-in" disabled={!canChooseSecretTarget || signingIn === editing.id}
                          onClick={() => startSignIn(editing.id, formAuth)}>
                          <Icon name="login" size={16} /> {t(editing.accountName ? 'signIn.again' : 'signIn.button', { provider: providerName(formAuth.provider) })}
                        </button>
                      ) : (
                        <span className="field-hint">{t('signIn.saveFirst', { provider: providerName(formAuth.provider) })}</span>
                      )}
                      {oauth.callbackUrl && <span className="field-hint">{t('signIn.callbackUrl')} <code>{oauth.callbackUrl}</code></span>}
                    </div>
                  )}

                  {!isSignIn(formAuth) && (formAuth?.secrets || []).map(slot => (
                    <div className="form-group" key={slot.name}>
                      <label htmlFor={`secret-${slot.name}`}><InfoTip text={slot.description || t('form.secretHint')} />{slot.label || slot.name} {slot.required && '*'}</label>
                      <SecretPicker id={`secret-${slot.name}`} value={formData.secrets[slot.name] || ''}
                        onChange={(value) => setMapField('secrets', slot.name, value)}
                        names={secretNames} onNamesChange={setSecretNames}
                        emptyLabel={t('form.chooseSecret')} placeholder={t('form.secretNamePlaceholder')}
                        suggestedName={`${(formData.name || formData.connectorKey || 'connector').trim()}-${slot.name}`.toLowerCase()} />
                    </div>
                  ))}
                </>
              )}

              {!canChooseSecretTarget && (
                <span className="field-hint"><Trans t={t} i18nKey="form.needsSecretPermission" values={{ permission: 'SecretManagement.Update' }} components={{ code: <code /> }} /></span>
              )}

              <div className="form-group">
                <label className="ai-connection-check mv-switch">
                  <input type="checkbox" checked={formData.isEnabled} onChange={(e) => setField('isEnabled', e.target.checked)} />
                  <InfoTip text={t('form.disabledHint')} />
                  <span>{t('common:values.enabled')}</span>
                </label>
              </div>

              {editing?.auditInfo && <AuditInfoCard auditInfo={editing.auditInfo} inline />}
            </div>

            <div className="form-modal-footer">
              <button className="btn-cancel" onClick={() => setShowFormModal(false)}>{t('common:actions.cancel')}</button>
              <button className="btn-submit" onClick={handleSubmit} data-tour="connectors.save" disabled={formLoading}>
                {formLoading ? t('common:state.saving') : (editing ? t('form.update') : t('createConnection'))}
              </button>
            </div>
          </div>
        </div>
      )}

      {showImport && (
        <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) setShowImport(false) }}>
          <div className="form-modal ai-connection-form-modal" role="dialog" aria-modal="true" aria-label={t('import.title')}>
            <div className="form-modal-header">
              <h2>{t('import.title')}</h2>
              <button className="modal-close-btn" onClick={() => setShowImport(false)} aria-label={t('common:actions.close')}><Icon name="close" size={20} /></button>
            </div>
            <div className="form-modal-body" data-tour-scope="connectors.import-form">
              {importError && <div className="form-error" role="alert"><Icon name="error" size={16} /><span>{importError}</span></div>}
              <div className="ai-connection-row">
                <div className="form-group">
                  <label htmlFor="importKey"><InfoTip text={t('import.keyHint')} />{t('catalog.key')} *</label>
                  <input id="importKey" type="text" className="form-input" value={importData.key} onChange={(e) => setImportData(prev => ({ ...prev, key: e.target.value }))} placeholder={t('import.keyPlaceholder')} autoComplete="off" spellCheck={false} />
                </div>
                <div className="form-group">
                  <label htmlFor="importName">{t('common:fields.name')}</label>
                  <input id="importName" type="text" className="form-input" value={importData.name} onChange={(e) => setImportData(prev => ({ ...prev, name: e.target.value }))} placeholder={t('import.namePlaceholder')} />
                </div>
              </div>
              <div className="form-group">
                <label htmlFor="importFile">{t('import.file')}</label>
                <FilePicker id="importFile" accept=".json,.yaml,.yml,application/json,application/yaml" onPick={handleFile} />
              </div>
              <div className="form-group">
                <label htmlFor="importUrl"><InfoTip text={t('import.urlHint')} />{t('import.url')}</label>
                <input id="importUrl" type="text" className="form-input" value={importData.url} disabled={!!importData.document}
                  onChange={(e) => setImportData(prev => ({ ...prev, url: e.target.value }))} placeholder="https://…/openapi.yaml" autoComplete="off" spellCheck={false} />
              </div>
            </div>
            <div className="form-modal-footer">
              <button className="btn-cancel" onClick={() => setShowImport(false)}>{t('common:actions.cancel')}</button>
              <button className="btn-submit" onClick={handleImport} data-tour="connectors.import-save" disabled={importLoading}>{importLoading ? t('import.importing') : t('common:actions.import')}</button>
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
  const { t } = useTranslation('connectors')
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
      setProblem(t('tester.errors.notObject'))
      return
    }

    setProblem('')
    setOccurrence(null)
    setRunning(true)

    try {
      const response = await connectorService.testAction(connection.id, actionName, input)
      if (response?.isSuccess === false) {
        setProblem(response.messages?.map(m => m.message).join(' ') || t('tester.errors.runFailed'))
        setRunning(false)
        return
      }
      reportToTour('connection test started')
      follow(dataOf(response))
    } catch (err) {
      setProblem(getApiErrorMessage(err, t('tester.errors.runFailed')))
      setRunning(false)
    }
  }

  const status = occurrence ? statusOf(occurrence.status) : null
  const input = parsedInput()

  return (
    <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) onClose() }}>
      <div className="form-modal connector-browse-modal" role="dialog" aria-modal="true" aria-label={t('tester.title', { name: connection.name })}>
        <div className="form-modal-header">
          <h2>{t('tester.title', { name: connection.name })}</h2>
          <button className="modal-close-btn" onClick={onClose} aria-label={t('common:actions.close')}><Icon name="close" size={20} /></button>
        </div>
        <div className="form-modal-body" data-tour-scope="connectors.test-form">
          {problem && <div className="form-error" role="alert"><Icon name="error" size={16} /><span>{problem}</span></div>}

          <div className="form-group">
            <label htmlFor="testAction">{action?.description && <InfoTip text={action.description} />}{t('tester.action')}</label>
            <Select id="testAction" className="form-input" value={actionName} onChange={(e) => chooseAction(e.target.value)}>
              {definition.actions.map(a => <option key={a.name} value={a.name}>{a.title || a.name}</option>)}
            </Select>
          </div>

          <JsonEditor label={t('catalog.input')} name="testInput" value={inputText} rows={8} onChange={(e) => setInputText(e.target.value)}
            hint={t('tester.inputHint')} />

          {action && (
            <details className="connector-action">
              <summary><span className="connector-schema-label">{t('tester.inputSchema')}</span></summary>
              <JsonView data={action.inputSchema} />
            </details>
          )}

          {input && (
            <details className="connector-action">
              <summary><span className="connector-schema-label">{t('tester.jobData')}</span></summary>
              <JsonView data={jobDataFor(connection.name, actionName, definition.version, input)} />
            </details>
          )}

          {occurrence && (
            <div className="connector-test-result">
              <div className="connector-test-status">
                <span className={`mv-status tone-${status.tone}`}><Icon name={status.icon} size={16} /> {status.label}</span>
                <Link to={`/occurrences/${occurrence.id}`}>{t('tester.openOccurrence')}</Link>
              </div>
              {occurrence.exception && <pre className="connector-test-error">{occurrence.exception}</pre>}
              {occurrence.result && <JsonView data={occurrence.result} />}
            </div>
          )}
        </div>
        <div className="form-modal-footer">
          <span className="field-hint connector-test-note">{t('tester.note', { job: 'Connector tests' })}</span>
          <button className="btn-cancel" onClick={onClose}>{t('common:actions.close')}</button>
          <button className="btn-submit" onClick={run} data-tour="connectors.run-test" disabled={running || !actionName}>{running ? t('tester.running') : t('common:actions.run')}</button>
        </div>
      </div>
    </div>
  )
}

export default ConnectorList
