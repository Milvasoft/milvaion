import { useState, useEffect, useCallback } from 'react'
import { useSearchParams } from 'react-router-dom'
import { useTranslation, Trans } from 'react-i18next'
import aiConnectionService from '../../services/aiConnectionService'
import secretService from '../../services/secretService'
import ModelList from './ModelList'
import SecretPicker from '../../components/SecretPicker'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import Modal from '../../components/Modal'
import Select from '../../components/Select'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { formatNumber } from '../../i18n/format'
import AuditInfoCard from '../../components/AuditInfoCard'
import TableActions, { ActionButton } from '../../components/TableActions'
import { TableEmpty, TableFooter } from '../../components/TableParts'
import { ListToolbar, ListSearch } from '../../components/ListPage'
// Shared list-page styling (header, table, form modal) lives in RoleList.css, scoped under .role-list.
import '../UserManagement/RoleList.css'
import '../Secrets/SecretList.css'
import './AiConnectionList.css'
import { PageHeader } from '../Settings/SettingsHubParts'
import { t as translate } from '../../i18n'
import { userCan } from '../../utils/permissions'

const NAME_PATTERN = /^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$/

const OPENAI_COMPATIBLE = 3

// Values of AiConnectionProvider on the API. Labels are read when shown, in the chosen language.
const getProviders = () => [
  { value: 0, label: 'Anthropic' },
  { value: 1, label: 'OpenAI' },
  { value: 2, label: 'Gemini' },
  { value: OPENAI_COMPATIBLE, label: translate('ai:connections.providers.openAiCompatible') }
]

const providerLabel = (provider) => getProviders().find(p => p.value === Number(provider))?.label || provider

// A yes/no setting that can also be left to the model family.
const triState = (value) => (value === true ? 'true' : value === false ? 'false' : '')
const fromTriState = (value) => (value === 'true' ? true : value === 'false' ? false : null)

const emptyForm = () => ({
  name: '', description: '', provider: 0, baseUrl: '', defaultModel: '', models: [], isDefault: false, secretName: '',
  inputPricePerMillion: '', outputPricePerMillion: '', cachedInputPricePerMillion: '', cacheWritePricePerMillion: '', isEnabled: true, allowPrivateAddress: false,
  contextWindow: '', maxTools: '', smallModel: '', jsonToolCalls: '', useForQuickSteps: false
})

const toNumber = (text) => (text === '' || text === null ? null : Number(text))

function AiConnectionList() {
  const { t } = useTranslation('ai')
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
      setError(getApiErrorMessage(err, t('connections.errors.load')))
    } finally {
      // Only the first load has nothing to show; later the page stays, so that the search box keeps its focus.
      setLoading(false)
    }
  }, [debouncedSearchTerm, t])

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
      models: connection.models || [],
      isDefault: !!connection.isDefault,
      secretName: connection.secretName || '',
      inputPricePerMillion: connection.inputPricePerMillion ?? '',
      outputPricePerMillion: connection.outputPricePerMillion ?? '',
      cachedInputPricePerMillion: connection.cachedInputPricePerMillion ?? '',
      cacheWritePricePerMillion: connection.cacheWritePricePerMillion ?? '',
      isEnabled: connection.isEnabled,
      allowPrivateAddress: connection.allowPrivateAddress === true,
      contextWindow: connection.contextWindow ?? '',
      maxTools: connection.maxTools ?? '',
      smallModel: triState(connection.smallModel),
      jsonToolCalls: triState(connection.jsonToolCalls),
      useForQuickSteps: connection.useForQuickSteps === true
    })
    setFormError('')
    setShowFormModal(true)
    loadSecretNames()
  }

  const handleSetDefault = async (connection) => {
    try {
      const response = await aiConnectionService.setDefault(connection.id)
      if (response?.isSuccess === false) throw new Error(getApiErrorMessage(response, t('connections.default.failed')))
      setConnections(list => list.map(c => ({ ...c, isDefault: c.id === connection.id })))
    } catch (err) {
      await showError(getApiErrorMessage(err, t('connections.default.failed')))
    }
  }

  const handleTest = async (connection) => {
    setTestingId(connection.id)

    try {
      const response = await aiConnectionService.test(connection.id)
      const result = response?.data

      if (response?.isSuccess === false) {
        await showError(response.messages?.[0]?.message || t('connections.errors.test'))
      } else if (result?.succeeded) {
        reportToTour('ai connection test succeeded')
        const tools = result.nativeTools ? t('connections.profile.toolsNative') : result.jsonTools ? t('connections.profile.toolsJson') : t('connections.profile.toolsNone')
        await showSuccess(`${t('connections.toast.testSucceeded', {
          model: result.model || connection.defaultModel,
          duration: formatNumber(result.durationMs),
          input: formatNumber(result.inputTokens ?? 0),
          output: formatNumber(result.outputTokens ?? 0)
        })} ${tools}`)
      } else {
        await showError(result?.error || t('connections.errors.noAnswer'))
      }
    } catch (err) {
      await showError(getApiErrorMessage(err, t('connections.errors.test')))
    } finally {
      setTestingId(null)
    }
  }

  // ?edit=<id> (a link from the command palette) opens that connection's form once the list is there,
  // for a user who may change it; the address then drops it, so a refresh shows the list.
  const [searchParams, setSearchParams] = useSearchParams()
  const wantedId = searchParams.get('edit')

  useEffect(() => {
    if (!wantedId || loading) return
    const wanted = connections.find(connection => String(connection.id) === wantedId)
    if (wanted && userCan('AiConnectionManagement.Update')) openEdit(wanted)
    setSearchParams(previous => {
      const next = new URLSearchParams(previous)
      next.delete('edit')
      return next
    }, { replace: true })
    // eslint-disable-next-line react-hooks/exhaustive-deps -- openEdit only sets state
  }, [wantedId, loading, connections, setSearchParams])

  const handleDelete = async (connection) => {
    const confirmed = await showConfirm(
      t('connections.delete.message', { name: connection.name }),
      t('connections.delete.title'),
      t('common:actions.delete'),
      t('common:actions.cancel')
    )
    if (!confirmed) return

    try {
      const response = await aiConnectionService.delete(connection.id)
      if (response?.isSuccess === false) {
        await showError(response.messages?.[0]?.message || t('connections.errors.delete'))
        return
      }
      reportToTour('ai connection deleted')
      await loadConnections()
      await showSuccess(t('connections.toast.deleted'))
    } catch (err) {
      await showError(getApiErrorMessage(err, t('connections.errors.delete')))
    }
  }

  const isCompatible = Number(formData.provider) === OPENAI_COMPATIBLE

  const validate = () => {
    if (!editing && !NAME_PATTERN.test(formData.name.trim())) return t('connections.validation.name')
    if (!formData.defaultModel.trim()) return t('connections.validation.defaultModel')
    if (!isCompatible && !formData.secretName.trim()) return t('connections.validation.secret')
    if (isCompatible && !formData.baseUrl.trim()) return t('connections.validation.baseUrl')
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
      models: formData.models.filter(m => m !== formData.defaultModel),
      secretName: formData.secretName.trim() || null,
      inputPricePerMillion: toNumber(formData.inputPricePerMillion),
      outputPricePerMillion: toNumber(formData.outputPricePerMillion),
      cachedInputPricePerMillion: toNumber(formData.cachedInputPricePerMillion),
      cacheWritePricePerMillion: toNumber(formData.cacheWritePricePerMillion),
      isEnabled: formData.isEnabled,
      allowPrivateAddress: formData.allowPrivateAddress,
      contextWindow: toNumber(formData.contextWindow),
      maxTools: toNumber(formData.maxTools),
      smallModel: fromTriState(formData.smallModel),
      jsonToolCalls: fromTriState(formData.jsonToolCalls),
      useForQuickSteps: formData.useForQuickSteps
    }

    try {
      const response = editing
        ? await aiConnectionService.update(editing.id, payload)
        : await aiConnectionService.create({ name: formData.name.trim(), ...payload })

      if (response?.isSuccess === false) {
        setFormError(response.messages?.map(m => m.message).join(' ') || t('connections.errors.save'))
        return
      }

      if (formData.isDefault && formData.isEnabled && !editing?.isDefault) {
        const made = await aiConnectionService.setDefault(editing ? editing.id : response?.data?.id ?? response?.data)

        if (made?.isSuccess === false) await showError(getApiErrorMessage(made, t('connections.default.failed')))
      }

      reportToTour('ai connection saved')
      setShowFormModal(false)
      loadConnections()
      await showSuccess(editing ? t('connections.toast.updated') : t('connections.toast.created'))
    } catch (err) {
      setFormError(getApiErrorMessage(err, t('connections.errors.save')))
    } finally {
      setFormLoading(false)
    }
  }

  if (loading) return <SkeletonTable rows={8} columns={5} />
  if (error && connections.length === 0 && !searchTerm) return <div className="error">{error}</div>

  // Keeps a secret that was deleted meanwhile visible in the list.

  return (
    <div className="page role-list secret-list ai-connection-list">
      <Modal {...modalProps} />

      <PageHeader icon="smart_toy" title={t('connections.title')} count={connections.length}>
        {canChooseSecretTarget && (
          <button className="create-btn" data-tour="ai-connections.new" onClick={openCreate}>
            <Icon name="add" size={18} />
            <span>{t('connections.create')}</span>
          </button>
        )}
      </PageHeader>

      <div className="secret-banner">
        <Icon name="info" size={20} />
        <span>
          <Trans t={t} i18nKey="connections.banner" values={{ example: '"connection": "name"' }} components={{ code: <code /> }} />
        </span>
      </div>

      {(connections.length > 0 || searchTerm || debouncedSearchTerm) && (
        <ListToolbar>
          <ListSearch value={searchTerm} onChange={setSearchTerm} placeholder={t('connections.search')} />
        </ListToolbar>
      )}

      {connections.length === 0 && !searchTerm && !debouncedSearchTerm ? (
        <div className="empty-state-card">
          <div className="empty-icon">
            <Icon name="smart_toy" size={64} />
          </div>
          <h3>{t('connections.empty.title')}</h3>
          <p>{t('connections.empty.text')}</p>
          {canChooseSecretTarget && <button className="empty-action-btn" onClick={openCreate}>{t('connections.empty.action')}</button>}
        </div>
      ) : (
        <div className="mv-table-card">
          <div className="mv-table-scroll">
            <table className="mv-table">
              <thead>
                <tr>
                  <th>{t('connections.columns.connection')}</th>
                  <th>{t('connections.columns.provider')}</th>
                  <th>{t('connections.columns.defaultModel')}</th>
                  <th>{t('connections.columns.secret')}</th>
                  <th className="mv-table-actions">{t('common:fields.actions')}</th>
                </tr>
              </thead>
              <tbody>
                {connections.length === 0 && <TableEmpty colSpan={5} icon="smart_toy" message={error || t('connections.noMatch')} />}
                {connections.map(connection => (
                  <tr key={connection.id} className="mv-table-row is-clickable" onClick={() => openEdit(connection)}>
                    <td>
                      <span className="mv-table-primary">{connection.name}{connection.isDefault && <span className="ai-connection-default" title={t('connections.default.hint')}><Icon name="star" size={13} filled />{t('connections.default.badge')}</span>}</span>
                      {connection.description && <span className="mv-table-muted">{connection.description}</span>}
                      {!connection.isEnabled && <span className="mv-table-muted ai-connection-disabled">{t('common:values.disabled')}</span>}
                    </td>
                    <td>
                      {providerLabel(connection.provider)}
                      {connection.baseUrl && <span className="mv-table-muted">{connection.baseUrl}{connection.allowPrivateAddress ? ` · ${t('connections.privateAllowed')}` : ''}</span>}
                    </td>
                    <td>
                      {connection.defaultModel}
                      {connection.models?.length > 0 && <span className="mv-table-muted">{connection.models.join(', ')}</span>}
                    </td>
                    <td>{connection.secretName || '—'}</td>
                    <td className="mv-table-actions">
                      <TableActions>
                        {!connection.isDefault && connection.isEnabled && (
                          <ActionButton
                            intent="primary"
                            icon="star"
                            title={t('connections.default.set')}
                            data-tour="ai-connections.default"
                            onClick={() => handleSetDefault(connection)}
                          />
                        )}
                        <ActionButton
                          intent="primary"
                          icon={testingId === connection.id ? 'progress_activity' : 'network_check'}
                          title={t('connections.testTitle')}
                          data-tour="ai-connections.test"
                          onClick={() => handleTest(connection)}
                          disabled={testingId !== null}
                          spinning={testingId === connection.id}
                        />
                        <ActionButton intent="edit" icon="edit" title={t('common:actions.edit')} onClick={() => openEdit(connection)} />
                        <ActionButton intent="danger" icon="delete" title={t('common:actions.delete')} onClick={() => handleDelete(connection)} />
                      </TableActions>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>

          <TableFooter totalCount={connections.length} noun={t('connections.noun')} />
        </div>
      )}

      {showFormModal && (
        <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) setShowFormModal(false) }}>
          <div className="form-modal ai-connection-form-modal" role="dialog" aria-modal="true" aria-label={editing ? t('connections.form.editTitle') : t('connections.form.createTitle')}>
            <div className="form-modal-header">
              <h2>{editing ? t('connections.form.editTitle') : t('connections.form.createTitle')}</h2>
              <button className="modal-close-btn" onClick={() => setShowFormModal(false)} aria-label={t('common:actions.close')}>
                <Icon name="close" size={20} />
              </button>
            </div>

            <div className="form-modal-body" data-tour-scope="ai-connections.form">
              {formError && <div className="form-error" role="alert"><Icon name="error" size={16} /><span>{formError}</span></div>}

              <div className="ai-connection-row">
                <div className="form-group">
                  <label htmlFor="aiName"><InfoTip text={editing ? t('connections.form.nameHintEdit') : t('connections.form.nameHintNew')} />{t('common:fields.name')} {!editing && '*'}</label>
                  <input
                    id="aiName"
                    type="text"
                    className="form-input"
                    value={formData.name}
                    onChange={(e) => setField('name', e.target.value)}
                    placeholder={t('connections.form.namePlaceholder')}
                    disabled={!!editing}
                    autoComplete="off"
                    spellCheck={false}
                  />
                </div>

                {canChooseSecretTarget && (
                  <div className="form-group">
                    <label htmlFor="aiProvider">{t('connections.form.provider')} *</label>
                    <Select id="aiProvider" className="form-input" value={formData.provider} onChange={(e) => setField('provider', Number(e.target.value))}>
                      {getProviders().map(p => <option key={p.value} value={p.value}>{p.label}</option>)}
                    </Select>
                  </div>
                )}
              </div>

              <div className="form-group">
                <label htmlFor="aiDescription">{t('common:fields.description')}</label>
                <input id="aiDescription" type="text" className="form-input" value={formData.description} onChange={(e) => setField('description', e.target.value)} placeholder={t('connections.form.descriptionPlaceholder')} />
              </div>

              {canChooseSecretTarget && (
                <>
                  <div className="form-group">
                    <label htmlFor="aiSecret"><InfoTip text={t('connections.form.secretHint')} />{t('connections.form.secret')} {!isCompatible && '*'}</label>
                    <SecretPicker id="aiSecret" value={formData.secretName} onChange={(value) => setField('secretName', value)}
                      names={secretNames} onNamesChange={setSecretNames}
                      emptyLabel={isCompatible ? t('connections.form.noKey') : t('connections.form.chooseSecret')}
                      placeholder={t('connections.form.secretPlaceholder')}
                      suggestedName={`${(formData.name || 'ai').trim()}-api-key`.toLowerCase()} />
                  </div>

                  <div className="form-group">
                    <label htmlFor="aiBaseUrl"><InfoTip text={t('connections.form.baseUrlHint')} />{t('connections.form.baseUrl')} {isCompatible && '*'}</label>
                    <input id="aiBaseUrl" type="text" className="form-input" value={formData.baseUrl} onChange={(e) => setField('baseUrl', e.target.value)} placeholder={isCompatible ? 'http://ollama:11434/v1' : t('connections.form.baseUrlPlaceholder')} autoComplete="off" spellCheck={false} />
                  </div>

                  {canAllowPrivateAddress && (
                    <div className="form-group">
                      <label className="ai-connection-check mv-switch">
                        <input type="checkbox" checked={formData.allowPrivateAddress} onChange={(e) => setField('allowPrivateAddress', e.target.checked)} />
                        <InfoTip text={t('connections.form.allowPrivateHint')} />
                        <span>{t('connections.form.allowPrivate')}</span>
                      </label>
                    </div>
                  )}
                </>
              )}

              {!canAllowPrivateAddress && formData.allowPrivateAddress && (
                <div className="form-group">
                  <span className="field-hint">{t('connections.form.privateAllowedByAdmin')}</span>
                </div>
              )}

              {!canChooseSecretTarget && (
                <span className="field-hint"><Trans t={t} i18nKey="connections.form.needsPermission" values={{ permission: 'SecretManagement.Update' }} components={{ code: <code /> }} /></span>
              )}

              <div className="form-group">
                <label htmlFor="aiModelAdd"><InfoTip text={t('connections.models.hint')} />{t('connections.models.title')} *</label>
                <ModelList defaultModel={formData.defaultModel} models={formData.models} onChange={(next) => setFormData(prev => ({ ...prev, ...next }))} />
              </div>

              <div className="form-group">
                <label className="ai-connection-check mv-switch">
                  <input type="checkbox" checked={formData.isDefault} disabled={!formData.isEnabled || editing?.isDefault} onChange={(e) => setField('isDefault', e.target.checked)} />
                  <InfoTip text={t('connections.models.projectDefaultHint')} />
                  <span>{formData.defaultModel ? t('connections.models.projectDefaultNamed', { model: formData.defaultModel }) : t('connections.models.projectDefault')}</span>
                </label>
              </div>

              <div className="ai-connection-row">
                <div className="form-group">
                  <label htmlFor="aiInputPrice">{t('connections.form.inputPrice')}</label>
                  <input id="aiInputPrice" type="number" min="0" step="any" className="form-input" value={formData.inputPricePerMillion} onChange={(e) => setField('inputPricePerMillion', e.target.value)} />
                </div>
                <div className="form-group">
                  <label htmlFor="aiOutputPrice">{t('connections.form.outputPrice')}</label>
                  <input id="aiOutputPrice" type="number" min="0" step="any" className="form-input" value={formData.outputPricePerMillion} onChange={(e) => setField('outputPricePerMillion', e.target.value)} />
                </div>
              </div>

              <div className="ai-connection-row">
                <div className="form-group">
                  <label htmlFor="aiCacheReadPrice"><InfoTip text={t('connections.form.cacheReadPriceHint')} />{t('connections.form.cacheReadPrice')}</label>
                  <input id="aiCacheReadPrice" type="number" min="0" step="any" className="form-input" value={formData.cachedInputPricePerMillion} onChange={(e) => setField('cachedInputPricePerMillion', e.target.value)} />
                </div>
                <div className="form-group">
                  <label htmlFor="aiCacheWritePrice"><InfoTip text={t('connections.form.cacheWritePriceHint')} />{t('connections.form.cacheWritePrice')}</label>
                  <input id="aiCacheWritePrice" type="number" min="0" step="any" className="form-input" value={formData.cacheWritePricePerMillion} onChange={(e) => setField('cacheWritePricePerMillion', e.target.value)} />
                </div>
              </div>

              <details className="ai-connection-profile">
                <summary data-tour="ai-connections.model-profile">{t('connections.profile.title')}{editing?.profile?.family ? ` · ${editing.profile.family}` : ''}</summary>
                <div className="ai-connection-row">
                  <div className="form-group">
                    <label htmlFor="aiContextWindow"><InfoTip text={t('connections.profile.contextWindowHint')} />{t('connections.profile.contextWindow')}</label>
                    <input id="aiContextWindow" type="number" min="1000" step="1000" className="form-input" value={formData.contextWindow} placeholder={editing?.profile ? String(editing.profile.contextWindow) : ''} onChange={(e) => setField('contextWindow', e.target.value)} />
                  </div>
                  <div className="form-group">
                    <label htmlFor="aiMaxTools"><InfoTip text={t('connections.profile.maxToolsHint')} />{t('connections.profile.maxTools')}</label>
                    <input id="aiMaxTools" type="number" min="1" max="200" className="form-input" value={formData.maxTools} placeholder={editing?.profile ? String(editing.profile.maxTools) : ''} onChange={(e) => setField('maxTools', e.target.value)} />
                  </div>
                </div>
                <div className="ai-connection-row">
                  <div className="form-group">
                    <label htmlFor="aiSmallModel"><InfoTip text={t('connections.profile.smallModelHint')} />{t('connections.profile.smallModel')}</label>
                    <Select id="aiSmallModel" className="form-input" value={formData.smallModel} onChange={(e) => setField('smallModel', e.target.value)}>
                      <option value="">{t('connections.profile.auto', { value: editing?.profile ? (editing.profile.smallModel ? t('common:values.yes') : t('common:values.no')) : '' })}</option>
                      <option value="true">{t('common:values.yes')}</option>
                      <option value="false">{t('common:values.no')}</option>
                    </Select>
                  </div>
                  <div className="form-group">
                    <label htmlFor="aiJsonTools"><InfoTip text={t('connections.profile.jsonToolCallsHint')} />{t('connections.profile.jsonToolCalls')}</label>
                    <Select id="aiJsonTools" className="form-input" value={formData.jsonToolCalls} onChange={(e) => setField('jsonToolCalls', e.target.value)}>
                      <option value="">{t('connections.profile.auto', { value: editing?.profile ? (editing.profile.jsonToolCalls ? t('common:values.yes') : t('common:values.no')) : '' })}</option>
                      <option value="true">{t('common:values.yes')}</option>
                      <option value="false">{t('common:values.no')}</option>
                    </Select>
                  </div>
                </div>
                <label className="ai-connection-check mv-switch">
                  <input type="checkbox" checked={formData.useForQuickSteps} onChange={(e) => setField('useForQuickSteps', e.target.checked)} />
                  <InfoTip text={t('connections.profile.quickStepsHint')} />
                  <span>{t('connections.profile.quickSteps')}</span>
                </label>
              </details>

              <div className="form-group">
                <label className="ai-connection-check mv-switch">
                  <input type="checkbox" checked={formData.isEnabled} onChange={(e) => setField('isEnabled', e.target.checked)} />
                  <InfoTip text={t('connections.form.enabledHint')} />
                  <span>{t('common:values.enabled')}</span>
                </label>
              </div>

              {editing?.auditInfo && <AuditInfoCard auditInfo={editing.auditInfo} inline />}
            </div>

            <div className="form-modal-footer">
              <button className="btn-cancel" onClick={() => setShowFormModal(false)}>{t('common:actions.cancel')}</button>
              <button className="btn-submit" data-tour="ai-connections.save" onClick={handleSubmit} disabled={formLoading}>
                {formLoading ? t('common:state.saving') : (editing ? t('connections.update') : t('connections.create'))}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  )
}

export default AiConnectionList
