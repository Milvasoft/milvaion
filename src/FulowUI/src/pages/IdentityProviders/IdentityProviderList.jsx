import { useState, useEffect, useCallback } from 'react'
import { useTranslation, Trans } from 'react-i18next'
import { t as translate } from '../../i18n'
import identityProviderService from '../../services/identityProviderService'
import roleService from '../../services/roleService'
import projectService from '../../services/projectService'
import { getProjectState } from '../../services/projectState'
import { oidcRedirectUri, oidcPostLogoutRedirectUri } from '../../services/oidcClient'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import Modal from '../../components/Modal'
import Select from '../../components/Select'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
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
      <label htmlFor={id}>{hint && !warning && <InfoTip text={hint} />}{label}</label>
      {children}
      {hint && warning && <span className="field-hint is-warning">{hint}</span>}
    </div>
  )
}

function IdentityProviderList() {
  const { t } = useTranslation('identity')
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
      setError(getApiErrorMessage(err, translate('identity:loadFailed')))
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
      if (result?.success) {
        reportToTour('identity provider test passed')
        await showSuccess(result.message, provider.name)
      } else await showError(result?.message || t('test.failed'), provider.name)
    } catch (err) {
      await showError(getApiErrorMessage(err, t('test.failed')), provider.name)
    } finally {
      setTestingId(null)
    }
  }

  const handleDelete = async (provider) => {
    const confirmed = await showConfirm(
      t('delete.confirm', { name: provider.name }),
      t('delete.title'),
      t('common:actions.delete'),
      t('common:actions.cancel')
    )
    if (!confirmed) return

    try {
      await identityProviderService.delete(provider.id)
      reportToTour('identity provider deleted')
      await loadProviders()
      await showSuccess(t('delete.success'))
    } catch (err) {
      await showError(getApiErrorMessage(err, t('delete.failed')))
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

      reportToTour('identity provider saved')
      closeForm()
      await loadProviders()
      await showSuccess(editing ? t('form.updated') : t('form.created'))
    } catch (err) {
      setFormError(getApiErrorMessage(err, t('form.saveFailed')))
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

  const checkField = (checked, onChange, label, hint) => (
    <div className="form-group">
      <label className="provider-check mv-switch">
        <input type="checkbox" checked={checked} onChange={(e) => onChange(e.target.checked)} disabled={readOnly} />
        {hint && <InfoTip text={hint} />}
        <span>{label}</span>
      </label>
    </div>
  )

  if (loading) return <SkeletonTable rows={4} columns={4} />
  if (error) return <div className="error">{error}</div>

  return (
    <div className="page role-list secret-list identity-provider-list">
      <Modal {...modalProps} />

      <PageHeader icon="passkey" title={t('title')} count={providers.length}>
        <button className="create-btn" onClick={openCreate} data-tour="single-sign-on.new" disabled={!encryptionReady} title={encryptionReady ? undefined : t('noEncryptionKey')}>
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
              i18nKey="encryptionBanner"
              values={{ setting: 'FulowConfig__Secrets__Database__EncryptionKey', command: 'openssl rand -base64 32' }}
              components={{ code: <code /> }}
            />
          </span>
        </div>
      )}

      <div className="secret-banner">
        <Icon name="info" size={20} />
        <span>{t('infoBanner')}</span>
      </div>

      <div className="mv-table-card">
        <div className="mv-table-scroll">
          <table className="mv-table">
            <thead>
              <tr>
                <th>{t('columns.provider')}</th>
                <th>{t('common:fields.type')}</th>
                <th>{t('common:fields.status')}</th>
                <th className="mv-table-actions">{t('common:fields.actions')}</th>
              </tr>
            </thead>
            <tbody>
              {providers.length === 0 && <TableEmpty colSpan={4} icon="passkey" message={t('empty')} />}
              {providers.map(provider => {
                const oidc = typeOf(provider) === OIDC

                return (
                  <tr key={provider.id || `config-${provider.name}`} className="mv-table-row is-clickable" onClick={() => openEdit(provider)}>
                    <td>
                      <span className="mv-table-primary">{provider.name}</span>
                      <span className="mv-table-muted">{oidc ? provider.oidc?.authority : provider.ldap?.host}</span>
                    </td>
                    <td>{oidc ? 'OIDC' : t('types.ldap')}</td>
                    <td>
                      <div className="provider-badges">
                        <span className={`ds-badge ${provider.enabled ? 'ds-badge-success' : 'ds-badge-neutral'}`}>{provider.enabled ? t('common:values.enabled') : t('common:values.disabled')}</span>
                        {provider.isReadOnly && <span className="ds-badge ds-badge-info">{t('badges.configFile')}</span>}
                        {provider.overridden && <span className="ds-badge ds-badge-warning">{t('badges.replaced')}</span>}
                        {provider.settingsUnreadable && <span className="ds-badge ds-badge-error">{t('badges.unreadable')}</span>}
                      </div>
                    </td>
                    <td className="mv-table-actions">
                      <TableActions>
                        {provider.isReadOnly ? (
                          <ActionButton icon="visibility" title={t('common:actions.view')} onClick={() => openEdit(provider)} />
                        ) : (
                          <>
                            <ActionButton
                              intent="primary"
                              icon={testingId === provider.id ? 'sync' : 'network_check'}
                              title={t('common:actions.test')}
                              data-tour="single-sign-on.test"
                              onClick={() => handleTest(provider)}
                              disabled={testingId !== null}
                              spinning={testingId === provider.id}
                            />
                            <ActionButton intent="edit" icon="edit" title={t('common:actions.edit')} onClick={() => openEdit(provider)} />
                            <ActionButton intent="danger" icon="delete" title={t('common:actions.delete')} onClick={() => handleDelete(provider)} />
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

        <TableFooter totalCount={providers.length} noun={t('noun', { count: providers.length })} />
      </div>

      {showFormModal && (
        <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) closeForm() }}>
          <div className="form-modal provider-form-modal" role="dialog" aria-modal="true" aria-label={readOnly ? t('form.viewTitle') : editing ? t('form.editTitle') : t('add')}>
            <div className="form-modal-header">
              <h2>{readOnly ? t('form.viewTitle') : editing ? t('form.editTitle') : t('add')}</h2>
              <button className="modal-close-btn" onClick={closeForm} aria-label={t('common:actions.close')}>
                <Icon name="close" size={20} />
              </button>
            </div>

            <div className="form-modal-body" data-tour-scope="single-sign-on.form">
              {formError && <div className="form-error" role="alert"><Icon name="error" size={16} /><span>{formError}</span></div>}

              {readOnly && (
                <div className="secret-banner">
                  <Icon name="info" size={20} />
                  <span>
                    <Trans t={t} i18nKey="form.readOnlyNotice" values={{ name: editing.name }} components={{ code: <code /> }} />
                  </span>
                </div>
              )}

              {!editing && (
                <div className="form-group">
                  <SegmentedFilter
                    label={t('form.providerType')}
                    options={[{ value: OIDC, label: 'OIDC' }, { value: LDAP, label: t('types.ldap') }]}
                    value={formData.type}
                    onChange={(type) => setFormData(prev => ({ ...prev, type }))}
                  />
                </div>
              )}

              <Field id="providerName" label={`${t('common:fields.name')} *`} hint={t('form.nameHint')}>
                <input
                  id="providerName"
                  type="text"
                  className="form-input"
                  value={formData.name}
                  onChange={(e) => setFormData(prev => ({ ...prev, name: e.target.value }))}
                  placeholder={isOidc ? t('form.namePlaceholderOidc') : t('form.namePlaceholderLdap')}
                  disabled={readOnly}
                  autoComplete="off"
                />
              </Field>

              {checkField(formData.enabled, (enabled) => setFormData(prev => ({ ...prev, enabled })), t('common:values.enabled'))}
              {!readOnly && !formData.enabled && <span className="field-hint">{t('form.enableHint')}</span>}

              {isOidc ? (
                <>
                  {textField('oidc', 'authority', `${t('form.oidc.authority')} *`, { placeholder: 'https://keycloak.example.com/realms/fulow', hint: t('form.oidc.authorityHint') })}
                  <div className="provider-fields">
                    {textField('oidc', 'clientId', `${t('form.oidc.clientId')} *`, { placeholder: 'fulow-spa' })}
                    {textField('oidc', 'audience', `${t('form.oidc.audience')} *`, formData.oidc.audience || !readOnly
                      ? { hint: t('form.oidc.audienceHint') }
                      : { hint: t('form.oidc.audienceMissing'), warning: true })}
                  </div>
                  {textField('oidc', 'clientSecret', t('form.oidc.clientSecret'), {
                    type: 'password',
                    placeholder: editing?.hasClientSecret ? t('form.keepValue') : t('form.oidc.clientSecretPlaceholder'),
                    hint: t('form.oidc.clientSecretHint'),
                  })}
                  <div className="provider-fields">
                    {textField('oidc', 'metadataAddress', t('form.oidc.metadataAddress'), { hint: t('form.oidc.metadataAddressHint') })}
                    {textField('oidc', 'validIssuers', t('form.oidc.validIssuers'), { hint: t('form.oidc.validIssuersHint') })}
                    {textField('oidc', 'nameClaim', t('form.oidc.nameClaim'))}
                    {textField('oidc', 'subjectClaim', t('form.oidc.subjectClaim'))}
                    {textField('oidc', 'rolesClaim', t('form.oidc.rolesClaim'))}
                    {textField('oidc', 'rolePrefix', t('form.oidc.rolePrefix'), { hint: t('form.oidc.rolePrefixHint') })}
                  </div>
                  {checkField(formData.oidc.requireHttpsMetadata, (value) => setOidc('requireHttpsMetadata', value), t('form.oidc.requireHttps'))}
                  {checkField(formData.oidc.endProviderSession, (value) => setOidc('endProviderSession', value), t('form.oidc.endProviderSession'),
                    formData.oidc.endProviderSession
                      ? t('form.oidc.endProviderSessionOn')
                      : t('form.oidc.endProviderSessionOff'))}
                  <span className="field-hint">
                    {t('form.oidc.redirectUri')} <code>{oidcRedirectUri()}</code><br />
                    {t('form.oidc.postLogoutRedirectUri')} <code>{oidcPostLogoutRedirectUri()}</code>
                  </span>
                </>
              ) : (
                <>
                  <div className="provider-fields">
                    {textField('ldap', 'host', `${t('form.ldap.host')} *`, { placeholder: 'ldap.example.com' })}
                    {textField('ldap', 'port', `${t('form.ldap.port')} *`, { type: 'number' })}
                  </div>
                  {checkField(formData.ldap.useSsl, (value) => setLdap('useSsl', value), t('form.ldap.useSsl'))}
                  {!formData.ldap.useSsl && <span className="field-hint is-warning">{t('form.ldap.noSslWarning')}</span>}
                  <div className="provider-fields">
                    {textField('ldap', 'baseDn', t('form.ldap.baseDn'), { placeholder: 'dc=corp,dc=example,dc=com' })}
                    {textField('ldap', 'userDnFormat', t('form.ldap.userDnFormat'), { placeholder: '{0}@corp.example.com', hint: t('form.ldap.userDnFormatHint') })}
                    {textField('ldap', 'bindDn', t('form.ldap.bindDn'), { placeholder: 'svc-fulow@corp.example.com' })}
                    {textField('ldap', 'bindPassword', t('form.ldap.bindPassword'), {
                      type: 'password',
                      placeholder: editing?.hasBindPassword ? t('form.keepValue') : '',
                      hint: t('form.ldap.bindPasswordHint'),
                    })}
                    {textField('ldap', 'userSearchFilter', t('form.ldap.userSearchFilter'))}
                    {textField('ldap', 'groupMemberAttribute', t('form.ldap.groupMemberAttribute'))}
                    {textField('ldap', 'rolePrefix', t('form.ldap.groupPrefix'), { hint: t('form.ldap.groupPrefixHint') })}
                  </div>
                </>
              )}

              <h3 className="provider-section"><InfoTip text={t('mappings.hint')} />{t('mappings.title')}</h3>

              {formData.roleMappings.map((mapping, index) => (
                <div className="role-mapping" key={index}>
                  <input
                    type="text"
                    className="form-input"
                    value={mapping.providerRole}
                    onChange={(e) => setMapping(index, { providerRole: e.target.value })}
                    placeholder={t('mappings.providerRole')}
                    aria-label={t('mappings.providerRole')}
                    disabled={readOnly}
                  />
                  <div className="role-mapping-roles">
                    {!readOnly && (
                      <Select
                        value=""
                        placeholder={t('mappings.addLocalRole')}
                        aria-label={t('mappings.addLocalRole')}
                        onChange={(e) => { if (e.target.value) setMapping(index, { localRoles: [...mapping.localRoles, e.target.value] }) }}
                      >
                        <option value="">{t('mappings.addLocalRole')}</option>
                        {localRoles.filter(role => !mapping.localRoles.includes(role)).map(role => <option key={role} value={role}>{role}</option>)}
                      </Select>
                    )}
                    {(projectRoles.length > 0 || (mapping.projects || []).length > 0) && (
                      <div className="role-mapping-projects">
                        {!readOnly && (
                          <div className="role-mapping-project-add">
                            <Select
                              value={grantDraft[index]?.project ?? ''}
                              aria-label={t('mappings.project')}
                              onChange={(e) => setGrantDraft(prev => ({ ...prev, [index]: { ...prev[index], project: e.target.value } }))}
                            >
                              <option value="">{t('mappings.projectPlaceholder')}</option>
                              <option value="*">{t('mappings.everyProject')}</option>
                              {projectSlugs.map(slug => <option key={slug} value={slug}>{slug}</option>)}
                            </Select>
                            <Select
                              value={grantDraft[index]?.role ?? ''}
                              aria-label={t('mappings.projectRole')}
                              onChange={(e) => setGrantDraft(prev => ({ ...prev, [index]: { ...prev[index], role: e.target.value } }))}
                            >
                              <option value="">{t('mappings.projectRolePlaceholder')}</option>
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
                              {t('mappings.addMembership')}
                            </button>
                          </div>
                        )}
                        <div className="role-chips">
                          {(mapping.projects || []).map(grant => (
                            <button
                              key={grant.project}
                              type="button"
                              className="role-chip is-project"
                              title={readOnly ? undefined : t('mappings.removeMembership', { project: grant.project })}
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
                          title={readOnly ? undefined : t('mappings.removeRole', { role })}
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
                      title={t('mappings.remove')}
                      onClick={() => setFormData(prev => ({ ...prev, roleMappings: prev.roleMappings.filter((_, i) => i !== index) }))}
                    />
                  )}
                </div>
              ))}

              {!readOnly && (
                <button
                  type="button"
                  className="link-btn"
                  data-tour="single-sign-on.add-role-mapping"
                  onClick={() => setFormData(prev => ({ ...prev, roleMappings: [...prev.roleMappings, { providerRole: '', localRoles: [], projects: [] }] }))}
                >
                  <Icon name="add" size={16} />
                  {t('mappings.add')}
                </button>
              )}
            </div>

            <div className="form-modal-footer">
              <button className="btn-cancel" onClick={closeForm}>{readOnly ? t('common:actions.close') : t('common:actions.cancel')}</button>
              {!readOnly && (
                <button className="btn-submit" onClick={handleSubmit} data-tour="single-sign-on.save" disabled={formLoading || !encryptionReady}>
                  {formLoading ? t('common:state.saving') : (editing ? t('form.update') : t('add'))}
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
