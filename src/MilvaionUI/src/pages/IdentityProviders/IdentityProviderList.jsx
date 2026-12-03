import { useState, useEffect, useCallback } from 'react'
import identityProviderService from '../../services/identityProviderService'
import roleService from '../../services/roleService'
import projectService from '../../services/projectService'
import { getProjectState } from '../../services/projectState'
import { oidcRedirectUri, oidcPostLogoutRedirectUri } from '../../services/oidcClient'
import Icon from '../../components/Icon'
import Modal from '../../components/Modal'
import Select from '../../components/Select'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import TableActions, { ActionButton } from '../../components/TableActions'
import { SegmentedFilter, TableEmpty, TableFooter } from '../../components/TableParts'
// Shared list-page styling lives in RoleList.css (.role-list) and SecretList.css (banner, .secret-list).
import '../UserManagement/RoleList.css'
import '../Secrets/SecretList.css'
import './IdentityProviderList.css'
import { PageHeader } from '../Settings/SettingsHubParts'

const OIDC = 1
const LDAP = 2

// The enum arrives as a number or a name.
const typeOf = (provider) => (provider.type === LDAP || provider.type === 'Ldap' ? LDAP : OIDC)
const isLocalRole = (role) => role.provider == null || role.provider === 0 || role.provider === 'Local'

const emptyOidc = () => ({
  authority: '', clientId: '', clientSecret: '', audience: '', metadataAddress: '', validIssuers: '', requireHttpsMetadata: true,
  nameClaim: 'preferred_username', subjectClaim: 'sub', rolesClaim: 'roles', rolePrefix: '', endProviderSession: true,
})

const emptyLdap = () => ({
  host: '', port: 636, useSsl: true, baseDn: '', bindDn: '', bindPassword: '', userDnFormat: '',
  userSearchFilter: '(sAMAccountName={0})', groupMemberAttribute: 'memberOf', rolePrefix: '',
})

const emptyForm = () => ({ type: OIDC, name: '', enabled: false, oidc: emptyOidc(), ldap: emptyLdap(), roleMappings: [] })

// Null values from the API would make the inputs uncontrolled.
const withValues = (defaults, values) => {
  const merged = { ...defaults }
  Object.keys(defaults).forEach(key => { if (values?.[key] != null) merged[key] = values[key] })
  return merged
}

function Field({ id, label, hint, warning, children }) {
  return (
    <div className="form-group">
      <label htmlFor={id}>{label}</label>
      {children}
      {hint && <span className={'field-hint' + (warning ? ' is-warning' : '')}>{hint}</span>}
    </div>
  )
}

function IdentityProviderList() {
  const [providers, setProviders] = useState([])
  const [encryptionReady, setEncryptionReady] = useState(true)
  const [localRoles, setLocalRoles] = useState([])
  const [projectRoles, setProjectRoles] = useState([])
  const [projectSlugs, setProjectSlugs] = useState([])
  const [grantDraft, setGrantDraft] = useState({})
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const [testingId, setTestingId] = useState(null)

  const [showFormModal, setShowFormModal] = useState(false)
  const [editing, setEditing] = useState(null)
  const [formData, setFormData] = useState(emptyForm())
  const [formLoading, setFormLoading] = useState(false)
  const [formError, setFormError] = useState('')

  const { modalProps, showConfirm, showSuccess, showError } = useModal()

  const loadProviders = useCallback(async () => {
    try {
      setError(null)
      const response = await identityProviderService.getAll()
      const data = response?.data || response
      setProviders(data?.providers || [])
      setEncryptionReady(data?.encryptionConfigured === true)
    } catch (err) {
      setError(getApiErrorMessage(err, 'Failed to load identity providers'))
    } finally {
      setLoading(false)
    }
  }, [])

  useEffect(() => {
    loadProviders()
    roleService.getAll({ rowCount: 500 })
      .then(response => {
        const roles = (response?.data?.data || response?.data || []).filter(isLocalRole)
        // Instance roles are granted directly; project roles through project memberships.
        setLocalRoles(roles.filter(role => role.scope !== 1).map(role => role.name))
        setProjectRoles(roles.filter(role => role.scope === 1).map(role => role.name))
      })
      .catch(() => setLocalRoles([]))
    projectService.getAll(false)
      .then(response => setProjectSlugs((response?.data || []).map(p => p.slug)))
      .catch(() => setProjectSlugs(getProjectState().projects.map(p => p.slug)))
  }, [loadProviders])

  const readOnly = editing?.isReadOnly === true
  const isOidc = formData.type === OIDC

  const setOidc = (key, value) => setFormData(prev => ({ ...prev, oidc: { ...prev.oidc, [key]: value } }))
  const setLdap = (key, value) => setFormData(prev => ({ ...prev, ldap: { ...prev.ldap, [key]: value } }))
  const setMapping = (index, change) => setFormData(prev => ({
    ...prev,
    roleMappings: prev.roleMappings.map((mapping, i) => (i === index ? { ...mapping, ...change } : mapping)),
  }))

  const closeForm = () => {
    // Drop a typed secret as soon as the form closes.
    setFormData(emptyForm())
    setShowFormModal(false)
  }

  const openCreate = () => {
    setEditing(null)
    setFormData(emptyForm())
    setFormError('')
    setShowFormModal(true)
  }

  const openEdit = (provider) => {
    setEditing(provider)
    setFormData({
      type: typeOf(provider),
      name: provider.name,
      enabled: provider.enabled,
      oidc: withValues(emptyOidc(), provider.oidc),
      ldap: withValues(emptyLdap(), provider.ldap),
      roleMappings: (provider.roleMappings || []).map(m => ({ providerRole: m.providerRole, localRoles: [...(m.localRoles || [])], projects: [...(m.projects || [])] })),
    })
    setFormError('')
    setShowFormModal(true)
  }

  const handleTest = async (provider) => {
    setTestingId(provider.id)
    try {
      const response = await identityProviderService.test(provider.id)
      const result = response?.data
      if (result?.success) await showSuccess(result.message, provider.name)
      else await showError(result?.message || 'The test failed.', provider.name)
    } catch (err) {
      await showError(getApiErrorMessage(err, 'The test failed.'), provider.name)
    } finally {
      setTestingId(null)
    }
  }

  const handleDelete = async (provider) => {
    const confirmed = await showConfirm(
      `"${provider.name}" will be deleted permanently. Its users stay, but can no longer sign in through it.`,
      'Delete Provider',
      'Delete',
      'Cancel'
    )
    if (!confirmed) return

    try {
      await identityProviderService.delete(provider.id)
      await loadProviders()
      await showSuccess('Provider deleted')
    } catch (err) {
      await showError(getApiErrorMessage(err, 'Failed to delete the provider.'))
    }
  }

  const handleSubmit = async () => {
    setFormLoading(true)
    setFormError('')

    const payload = {
      name: formData.name.trim(),
      enabled: formData.enabled,
      roleMappings: formData.roleMappings,
      ...(isOidc ? { oidc: formData.oidc } : { ldap: { ...formData.ldap, port: Number(formData.ldap.port) || 0 } }),
    }

    try {
      if (editing) await identityProviderService.update(editing.id, payload)
      else await identityProviderService.create({ type: formData.type, ...payload })

      closeForm()
      await loadProviders()
      await showSuccess(editing ? 'Provider updated' : 'Provider created')
    } catch (err) {
      setFormError(getApiErrorMessage(err, 'Failed to save the provider.'))
    } finally {
      setFormLoading(false)
    }
  }

  const textField = (section, key, label, options = {}) => {
    const values = section === 'oidc' ? formData.oidc : formData.ldap
    const set = section === 'oidc' ? setOidc : setLdap
    const id = `${section}-${key}`

    return (
      <Field id={id} label={label} hint={options.hint} warning={options.warning}>
        <input
          id={id}
          type={options.type || 'text'}
          className="form-input"
          value={values[key]}
          onChange={(e) => set(key, e.target.value)}
          placeholder={options.placeholder}
          disabled={readOnly}
          autoComplete={options.type === 'password' ? 'new-password' : 'off'}
          spellCheck={false}
        />
      </Field>
    )
  }

  const checkField = (checked, onChange, label) => (
    <div className="form-group">
      <label className="provider-check">
        <input type="checkbox" checked={checked} onChange={(e) => onChange(e.target.checked)} disabled={readOnly} />
        <span>{label}</span>
      </label>
    </div>
  )

  if (loading) return <SkeletonTable rows={4} columns={4} />
  if (error) return <div className="error">{error}</div>

  return (
    <div className="page role-list secret-list identity-provider-list">
      <Modal {...modalProps} />

      <PageHeader icon="passkey" title="Single Sign-On" count={providers.length}>
        <button className="create-btn" onClick={openCreate} disabled={!encryptionReady} title={encryptionReady ? undefined : 'The server has no encryption key'}>
          <Icon name="add" size={18} />
          <span>Add Provider</span>
        </button>
      </PageHeader>

      {!encryptionReady && (
        <div className="secret-banner is-warning">
          <Icon name="warning" size={20} />
          <span>
            Providers cannot be saved on this server: it has no encryption key. Set <code>MilvaionConfig__Secrets__Database__EncryptionKey</code> to
            base64 of 32 random bytes (for example <code>openssl rand -base64 32</code>) on the API and restart it.
          </span>
        </div>
      )}

      <div className="secret-banner">
        <Icon name="info" size={20} />
        <span>
          A provider decides who can sign in, so only a super admin can change one. Changes apply at once, without a restart.
          Password login for local users, including the root user, always works.
        </span>
      </div>

      <div className="mv-table-card">
        <div className="mv-table-scroll">
          <table className="mv-table">
            <thead>
              <tr>
                <th>Provider</th>
                <th>Type</th>
                <th>Status</th>
                <th className="mv-table-actions">Actions</th>
              </tr>
            </thead>
            <tbody>
              {providers.length === 0 && <TableEmpty colSpan={4} icon="passkey" message="No identity providers. Users sign in with their password." />}
              {providers.map(provider => {
                const oidc = typeOf(provider) === OIDC

                return (
                  <tr key={provider.id || `config-${provider.name}`} className="mv-table-row is-clickable" onClick={() => openEdit(provider)}>
                    <td>
                      <span className="mv-table-primary">{provider.name}</span>
                      <span className="mv-table-muted">{oidc ? provider.oidc?.authority : provider.ldap?.host}</span>
                    </td>
                    <td>{oidc ? 'OIDC' : 'LDAP / AD'}</td>
                    <td>
                      <div className="provider-badges">
                        <span className={`ds-badge ${provider.enabled ? 'ds-badge-success' : 'ds-badge-neutral'}`}>{provider.enabled ? 'Enabled' : 'Disabled'}</span>
                        {provider.isReadOnly && <span className="ds-badge ds-badge-info">Configuration file</span>}
                        {provider.overridden && <span className="ds-badge ds-badge-warning">Replaced</span>}
                        {provider.settingsUnreadable && <span className="ds-badge ds-badge-error">Settings unreadable</span>}
                      </div>
                    </td>
                    <td className="mv-table-actions">
                      <TableActions>
                        {provider.isReadOnly ? (
                          <ActionButton icon="visibility" title="View" onClick={() => openEdit(provider)} />
                        ) : (
                          <>
                            <ActionButton
                              intent="primary"
                              icon={testingId === provider.id ? 'sync' : 'network_check'}
                              title="Test"
                              onClick={() => handleTest(provider)}
                              disabled={testingId !== null}
                              spinning={testingId === provider.id}
                            />
                            <ActionButton intent="edit" icon="edit" title="Edit" onClick={() => openEdit(provider)} />
                            <ActionButton intent="danger" icon="delete" title="Delete" onClick={() => handleDelete(provider)} />
                          </>
                        )}
                      </TableActions>
                    </td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        </div>

        <TableFooter totalCount={providers.length} noun="providers" />
      </div>

      {showFormModal && (
        <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) closeForm() }}>
          <div className="form-modal provider-form-modal">
            <div className="form-modal-header">
              <h2>{readOnly ? 'Provider' : editing ? 'Edit Provider' : 'Add Provider'}</h2>
              <button className="modal-close-btn" onClick={closeForm} aria-label="Close">
                <Icon name="close" size={20} />
              </button>
            </div>

            <div className="form-modal-body">
              {formError && <div className="form-error"><Icon name="error" size={16} /><span>{formError}</span></div>}

              {readOnly && (
                <div className="secret-banner">
                  <Icon name="info" size={20} />
                  <span>
                    This provider comes from the configuration file. To change it here, add a provider named <code>{editing.name}</code>; it replaces this one.
                  </span>
                </div>
              )}

              {!editing && (
                <div className="form-group">
                  <SegmentedFilter
                    label="Provider type"
                    options={[{ value: OIDC, label: 'OIDC' }, { value: LDAP, label: 'LDAP / AD' }]}
                    value={formData.type}
                    onChange={(type) => setFormData(prev => ({ ...prev, type }))}
                  />
                </div>
              )}

              <Field id="providerName" label="Name *" hint="Shown on the login page.">
                <input
                  id="providerName"
                  type="text"
                  className="form-input"
                  value={formData.name}
                  onChange={(e) => setFormData(prev => ({ ...prev, name: e.target.value }))}
                  placeholder={isOidc ? 'e.g. Keycloak' : 'e.g. Active Directory'}
                  disabled={readOnly}
                  autoComplete="off"
                />
              </Field>

              {checkField(formData.enabled, (enabled) => setFormData(prev => ({ ...prev, enabled })), 'Enabled')}
              {!readOnly && !formData.enabled && <span className="field-hint">Save it disabled, run the test, then enable it.</span>}

              {isOidc ? (
                <>
                  {textField('oidc', 'authority', 'Authority *', { placeholder: 'https://keycloak.example.com/realms/milvaion', hint: 'Issuer address, exactly as the provider reports it.' })}
                  <div className="provider-fields">
                    {textField('oidc', 'clientId', 'Client id *', { placeholder: 'milvaion-spa' })}
                    {textField('oidc', 'audience', 'Audience *', formData.oidc.audience || !readOnly
                      ? { hint: 'Usually the client id. Tokens issued to other applications are refused.' }
                      : { hint: 'Without an audience, tokens issued to other applications are accepted too.', warning: true })}
                  </div>
                  {textField('oidc', 'clientSecret', 'Client secret', {
                    type: 'password',
                    placeholder: editing?.hasClientSecret ? 'Leave empty to keep the current value' : 'Not needed for a public client',
                    hint: 'Stored encrypted. It cannot be viewed after saving.',
                  })}
                  <div className="provider-fields">
                    {textField('oidc', 'metadataAddress', 'Metadata address', { hint: 'When the server reaches the provider on another address than the browser.' })}
                    {textField('oidc', 'validIssuers', 'Valid issuers', { hint: 'Extra issuer values, comma-separated.' })}
                    {textField('oidc', 'nameClaim', 'Name claim')}
                    {textField('oidc', 'subjectClaim', 'Subject claim')}
                    {textField('oidc', 'rolesClaim', 'Roles claim')}
                    {textField('oidc', 'rolePrefix', 'Role prefix', { hint: 'Only roles starting with this are used.' })}
                  </div>
                  {checkField(formData.oidc.requireHttpsMetadata, (value) => setOidc('requireHttpsMetadata', value), 'Require HTTPS')}
                  {checkField(formData.oidc.endProviderSession, (value) => setOidc('endProviderSession', value), 'Sign out at the provider too')}
                  <span className="field-hint">
                    {formData.oidc.endProviderSession
                      ? 'Signing out of Milvaion also ends the session at the provider, which then returns to the login page.'
                      : 'Users stay signed in at the provider, so their next sign-in asks for no password.'}
                  </span>
                  <span className="field-hint">
                    Redirect URI: <code>{oidcRedirectUri()}</code><br />
                    Post-logout redirect URI: <code>{oidcPostLogoutRedirectUri()}</code>
                  </span>
                </>
              ) : (
                <>
                  <div className="provider-fields">
                    {textField('ldap', 'host', 'Host *', { placeholder: 'ldap.example.com' })}
                    {textField('ldap', 'port', 'Port *', { type: 'number' })}
                  </div>
                  {checkField(formData.ldap.useSsl, (value) => setLdap('useSsl', value), 'Use SSL (LDAPS)')}
                  {!formData.ldap.useSsl && <span className="field-hint is-warning">Passwords cross the network unencrypted without SSL.</span>}
                  <div className="provider-fields">
                    {textField('ldap', 'baseDn', 'Search base', { placeholder: 'dc=corp,dc=example,dc=com' })}
                    {textField('ldap', 'userDnFormat', 'User DN format', { placeholder: '{0}@corp.example.com', hint: '{0} is the user name.' })}
                    {textField('ldap', 'bindDn', 'Service account', { placeholder: 'svc-milvaion@corp.example.com' })}
                    {textField('ldap', 'bindPassword', 'Service account password', {
                      type: 'password',
                      placeholder: editing?.hasBindPassword ? 'Leave empty to keep the current value' : '',
                      hint: 'Stored encrypted. Enter it again when the host, port or SSL setting changes.',
                    })}
                    {textField('ldap', 'userSearchFilter', 'User search filter')}
                    {textField('ldap', 'groupMemberAttribute', 'Group attribute')}
                    {textField('ldap', 'rolePrefix', 'Group prefix', { hint: 'Only groups starting with this are used.' })}
                  </div>
                </>
              )}

              <h3 className="provider-section">Role mappings</h3>
              <span className="field-hint">
                Grants local roles, or project memberships with a project role, to the holders of a provider role or group. Roles without a mapping appear on the Roles page with no permissions until you assign some. Memberships from a mapping are replaced at every sign-in.
              </span>
              <br />

              {formData.roleMappings.map((mapping, index) => (
                <div className="role-mapping" key={index}>
                  <input
                    type="text"
                    className="form-input"
                    value={mapping.providerRole}
                    onChange={(e) => setMapping(index, { providerRole: e.target.value })}
                    placeholder="Provider role"
                    aria-label="Provider role"
                    disabled={readOnly}
                  />
                  <div className="role-mapping-roles">
                    {!readOnly && (
                      <Select
                        value=""
                        placeholder="Add local role…"
                        aria-label="Add local role"
                        onChange={(e) => { if (e.target.value) setMapping(index, { localRoles: [...mapping.localRoles, e.target.value] }) }}
                      >
                        <option value="">Add local role…</option>
                        {localRoles.filter(role => !mapping.localRoles.includes(role)).map(role => <option key={role} value={role}>{role}</option>)}
                      </Select>
                    )}
                    {(projectRoles.length > 0 || (mapping.projects || []).length > 0) && (
                      <div className="role-mapping-projects">
                        {!readOnly && (
                          <div className="role-mapping-project-add">
                            <Select
                              value={grantDraft[index]?.project ?? ''}
                              aria-label="Project"
                              onChange={(e) => setGrantDraft(prev => ({ ...prev, [index]: { ...prev[index], project: e.target.value } }))}
                            >
                              <option value="">Project…</option>
                              <option value="*">Every project (*)</option>
                              {projectSlugs.map(slug => <option key={slug} value={slug}>{slug}</option>)}
                            </Select>
                            <Select
                              value={grantDraft[index]?.role ?? ''}
                              aria-label="Project role"
                              onChange={(e) => setGrantDraft(prev => ({ ...prev, [index]: { ...prev[index], role: e.target.value } }))}
                            >
                              <option value="">Project role…</option>
                              {projectRoles.map(role => <option key={role} value={role}>{role}</option>)}
                            </Select>
                            <button
                              type="button"
                              className="link-btn"
                              disabled={!grantDraft[index]?.project || !grantDraft[index]?.role}
                              onClick={() => {
                                const grant = grantDraft[index]
                                setMapping(index, { projects: [...(mapping.projects || []).filter(p => p.project !== grant.project), { project: grant.project, role: grant.role }] })
                                setGrantDraft(prev => ({ ...prev, [index]: {} }))
                              }}
                            >
                              <Icon name="add" size={16} />
                              Add membership
                            </button>
                          </div>
                        )}
                        <div className="role-chips">
                          {(mapping.projects || []).map(grant => (
                            <button
                              key={grant.project}
                              type="button"
                              className="role-chip is-project"
                              title={readOnly ? undefined : `Remove the membership in ${grant.project}`}
                              disabled={readOnly}
                              onClick={() => setMapping(index, { projects: mapping.projects.filter(p => p.project !== grant.project) })}
                            >
                              <Icon name="folder_shared" size={14} />
                              {grant.project}: {grant.role}
                              {!readOnly && <Icon name="close" size={14} />}
                            </button>
                          ))}
                        </div>
                      </div>
                    )}
                    <div className="role-chips">
                      {mapping.localRoles.map(role => (
                        <button
                          key={role}
                          type="button"
                          className="role-chip"
                          title={readOnly ? undefined : `Remove ${role}`}
                          disabled={readOnly}
                          onClick={() => setMapping(index, { localRoles: mapping.localRoles.filter(r => r !== role) })}
                        >
                          {role}
                          {!readOnly && <Icon name="close" size={14} />}
                        </button>
                      ))}
                    </div>
                  </div>
                  {!readOnly && (
                    <ActionButton
                      intent="danger"
                      icon="delete"
                      title="Remove mapping"
                      onClick={() => setFormData(prev => ({ ...prev, roleMappings: prev.roleMappings.filter((_, i) => i !== index) }))}
                    />
                  )}
                </div>
              ))}

              {!readOnly && (
                <button
                  type="button"
                  className="link-btn"
                  onClick={() => setFormData(prev => ({ ...prev, roleMappings: [...prev.roleMappings, { providerRole: '', localRoles: [], projects: [] }] }))}
                >
                  <Icon name="add" size={16} />
                  Add mapping
                </button>
              )}
            </div>

            <div className="form-modal-footer">
              <button className="btn-cancel" onClick={closeForm}>{readOnly ? 'Close' : 'Cancel'}</button>
              {!readOnly && (
                <button className="btn-submit" onClick={handleSubmit} disabled={formLoading || !encryptionReady}>
                  {formLoading ? 'Saving...' : (editing ? 'Update Provider' : 'Add Provider')}
                </button>
              )}
            </div>
          </div>
        </div>
      )}
    </div>
  )
}

export default IdentityProviderList
