import { useCallback, useEffect, useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import workflowService from '../../services/workflowService'
import secretService from '../../services/secretService'
import ModalPortal from '../../components/ModalPortal'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import Select from '../../components/Select'
import SecretPicker from '../../components/SecretPicker'
import JsonView from '../../components/JsonView'
import TableActions, { ActionButton } from '../../components/TableActions'
import { formatDate } from '../../utils/dateUtils'
import { copyText } from '../../utils/clipboard'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { WEBHOOK_PRESETS, curlExample, presetFormOf, triggerPayload, webhookUrl } from './webhookTrigger'
import { CALLED_KINDS, TRIGGER_KINDS, defaultEventForm, eventConfigFromForm, eventFormFromTrigger, eventTriggerPayload, isScheduledKind, kindIcon, triggerSource, triggerState } from './eventTriggers'
import EventTriggerFields from './EventTriggerFields'
import PageTriggerFields from './PageTriggerFields'
import EndpointTriggerFields from './EndpointTriggerFields'
import { defaultEndpointForm, endpointFormFromTrigger, endpointSource, endpointTriggerPayload, openApiFileName, openApiUrl, projectSlug } from './endpointTriggers'
import { defaultPageForm, embedSnippet, isPageKind, pageFormFromTrigger, pageSource, pageTriggerPayload, pageUrl } from './pageTriggers'
import useDataChanged from '../../hooks/useDataChanged'

const emptyWebhookForm = () => ({ kind: 'Webhook', name: '', secretName: '', responseTimeoutSeconds: '', rateLimitPerMinute: '60', isEnabled: true, ...presetFormOf(null) })

function formFor(kind) {
  if (kind === 'Webhook') return emptyWebhookForm()
  if (kind === 'Endpoint') return defaultEndpointForm()

  return isPageKind(kind) ? defaultPageForm(kind) : defaultEventForm(kind)
}

/** Whether a kind is reached with an address of its own (a webhook, a form, a chat), shown once. */
const hasAddress = (kind) => !kind || kind === 'Webhook' || isPageKind(kind)

/** Whether a kind is called rather than watching on its own: it has no state to reset and nothing to test. */
const isCalled = (kind) => !kind || CALLED_KINDS.includes(kind)

/** The token of a trigger, shown once. It cannot be read again; rotating makes a new one. */
function TokenDialog({ token, onClose }) {
  const { t } = useTranslation('workflows')
  const [copied, setCopied] = useState(null)
  const page = isPageKind(token.kind)
  const url = page ? pageUrl(token.path) : webhookUrl(token.path)
  const snippet = token.kind === 'Chat' && token.token ? embedSnippet({ token: token.token, title: token.title }) : ''
  const heading = page ? t(`triggers.page.addressTitle.${token.kind}`) : t('triggers.addressTitle')

  const copy = async (what, text) => {
    await copyText(text)
    setCopied(what)
  }

  return (
    <ModalPortal>
    <div className="modal-overlay" onClick={e => { if (e.target === e.currentTarget) onClose() }}>
      <div className="modal-content wft-token" role="dialog" aria-modal="true" aria-label={heading}>
        <div className="modal-header">
          <h2><Icon name={page ? kindIcon(token.kind) : 'key'} size={22} /> {heading}</h2>
          <button className="modal-close-btn" onClick={onClose} aria-label={t('common:actions.close')}><Icon name="close" size={20} /></button>
        </div>
        <div className="modal-body">
          <p className="wft-warning"><Icon name="warning" size={16} /> {page ? t('triggers.page.warning') : t('triggers.warning')}</p>
          <div className="wft-copy">
            <code>{url}</code>
            <button type="button" className="dtl-btn dtl-btn--secondary dtl-btn--sm" data-tour="triggers.copy-address" onClick={() => copy('url', url)}>
              <Icon name={copied === 'url' ? 'check' : 'content_copy'} size={14} /> {copied === 'url' ? t('common:actions.copied') : t('common:actions.copy')}
            </button>
          </div>
          {page ? (
            <>
              <p className="wft-hint">{t(`triggers.page.addressHint.${token.kind}`)}</p>
              <a className="wft-open-page" href={url} target="_blank" rel="noopener noreferrer"><Icon name="open_in_new" size={14} /> {t('triggers.page.open')}</a>
              {snippet && (
                <>
                  <span className="wft-label">{t('triggers.page.embedTitle')}</span>
                  <p className="wft-hint">{t('triggers.page.embedHint')}</p>
                  <pre className="wft-example">{snippet}</pre>
                  <button type="button" className="dtl-btn dtl-btn--secondary dtl-btn--sm wft-copy-snippet" onClick={() => copy('snippet', snippet)}>
                    <Icon name={copied === 'snippet' ? 'check' : 'content_copy'} size={14} /> {copied === 'snippet' ? t('common:actions.copied') : t('triggers.page.copyEmbed')}
                  </button>
                </>
              )}
            </>
          ) : token.preset ? (
            <p className="wft-hint">{t(`triggers.presetAddressHints.${token.preset}`)}</p>
          ) : (
            <>
              <p className="wft-hint">{token.signed ? t('triggers.signedHint') : t('triggers.callHint')}</p>
              <pre className="wft-example">{curlExample(url, token.signed)}</pre>
            </>
          )}
        </div>
        <div className="modal-footer">
          <button className="wfd-btn wfd-btn-primary" onClick={onClose}>{t('common:actions.done')}</button>
        </div>
      </div>
    </div>
    </ModalPortal>
  )
}

TokenDialog.propTypes = { token: PropTypes.object.isRequired, onClose: PropTypes.func.isRequired }

/** What a test of an event trigger found: the events it read, whether the condition held, and the input a run would get. */
function TestDialog({ test, onClose }) {
  const { t } = useTranslation('workflows')
  const result = test.result

  return (
    <ModalPortal>
    <div className="modal-overlay" onClick={e => { if (e.target === e.currentTarget) onClose() }}>
      <div className="modal-content wft-form wft-test" role="dialog" aria-modal="true" aria-label={t('triggers.testTitle', { name: test.name })}>
        <div className="modal-header">
          <h2><Icon name="science" size={22} /> {t('triggers.testTitle', { name: test.name })}</h2>
          <button className="modal-close-btn" onClick={onClose} aria-label={t('common:actions.close')}><Icon name="close" size={20} /></button>
        </div>
        <div className="modal-body">
          <p className="wft-hint">{t('triggers.testHint')}</p>
          {!result && !test.error && <p className="wft-hint">{t('triggers.testing')}</p>}
          {test.error && <div className="wft-error" role="alert"><Icon name="error" size={16} /> {test.error}</div>}
          {result && (
            <>
              <div className={result.success ? 'wft-test-ok' : 'wft-error'} role="status">
                <Icon name={result.success ? 'check_circle' : 'error'} size={16} /> {result.message || (result.success ? t('triggers.testOk') : t('triggers.testNotOk'))}
              </div>
              {result.success && !result.events?.length && <p className="wft-hint">{t('triggers.testNoEvents')}</p>}
              {(result.events ?? []).map((item, index) => (
                <div className="wft-test-event" key={index}>
                  <div className="wft-test-event-head">
                    <span>{t('triggers.event')} {index + 1}</span>
                    {item.error
                      ? <span className="wft-state tone-error"><Icon name="error" size={14} /> {t('triggers.state.error')}</span>
                      : <span className={'wft-state ' + (item.conditionMet ? 'tone-active' : 'tone-off')}>{item.conditionMet ? t('triggers.conditionMet') : t('triggers.conditionNotMet')}</span>}
                  </div>
                  {item.error && <div className="wft-error">{item.error}</div>}
                  <JsonView data={item.event ?? null} name={t('triggers.event')} maxHeight={220} collapsible />
                  {item.conditionMet && item.input !== undefined && item.input !== null && (
                    <>
                      <span className="wft-label">{t('triggers.runInput')}</span>
                      <JsonView data={item.input} name="input" maxHeight={220} collapsible />
                    </>
                  )}
                </div>
              ))}
            </>
          )}
        </div>
        <div className="modal-footer">
          <button className="wfd-btn wfd-btn-primary" onClick={onClose}>{t('common:actions.close')}</button>
        </div>
      </div>
    </div>
    </ModalPortal>
  )
}

TestDialog.propTypes = { test: PropTypes.object.isRequired, onClose: PropTypes.func.isRequired }

/** The state of a trigger in the list: runs, checks, the last value and the last error. */
function TriggerState({ trigger }) {
  const { t } = useTranslation('workflows')
  const { tone, label } = triggerState(trigger)
  const event = !isCalled(trigger.kind)

  return (
    <div className="wft-state-cell">
      <span className={'wft-state tone-' + tone}>{t(`triggers.state.${label ?? tone}`)}</span>
      <span className="mv-table-muted">
        {t('triggers.fired', { count: trigger.fireCount ?? 0 })}
        {' · '}
        {trigger.lastTriggeredAt ? t('triggers.lastRun', { when: formatDate(trigger.lastTriggeredAt) }) : t('triggers.lastRun', { when: t('common:state.never') })}
      </span>
      {event && trigger.isEnabled && isScheduledKind(trigger.kind) && trigger.nextCheckAt && (
        <span className="mv-table-muted">{t('triggers.nextCheck', { when: formatDate(trigger.nextCheckAt) })}</span>
      )}
      {event && trigger.lastCheckedAt && <span className="mv-table-muted">{t('triggers.lastChecked', { when: formatDate(trigger.lastCheckedAt) })}</span>}
      {event && trigger.watermark && <span className="mv-table-muted wft-watermark" title={trigger.watermark}>{t('triggers.watermark', { value: trigger.watermark })}</span>}
      {event && trigger.lastError && (
        <span className="wft-last-error" title={trigger.lastError}>
          <Icon name="error" size={14} /> {trigger.lastErrorAt ? `${t('triggers.lastErrorAt', { when: formatDate(trigger.lastErrorAt) })} ` : ''}{trigger.lastError}
        </span>
      )}
    </div>
  )
}

TriggerState.propTypes = { trigger: PropTypes.object.isRequired }

const POLL_MS = 5000

/**
 * The triggers of a workflow: webhooks (POST /hooks/{token}), public pages (a form at /f/{token}, a chat at /c/{token})
 * and event triggers (flow, polling, mail, queue, file).
 */
function WorkflowTriggers({ workflowId, showConfirm, showError, addRequest = 0 }) {
  const { t } = useTranslation('workflows')
  const [triggers, setTriggers] = useState(null)
  const [error, setError] = useState(null)
  const [form, setForm] = useState(null)
  const [editing, setEditing] = useState(null)
  const [formError, setFormError] = useState('')
  const [busy, setBusy] = useState(false)
  const [token, setToken] = useState(null)
  const [test, setTest] = useState(null)
  const [secretNames, setSecretNames] = useState(null)
  const [openApiCopied, setOpenApiCopied] = useState(false)

  const load = useCallback(async () => {
    try {
      setTriggers((await workflowService.getTriggers(workflowId))?.data ?? [])
      setError(null)
    } catch (err) {
      setError(getApiErrorMessage(err, t('triggers.loadFailed')))
    }
  }, [workflowId, t])

  useDataChanged(() => load())

  useEffect(() => { load() }, [load])

  // Counts, last runs and states change on their own (a webhook call, a poll): read again while the list is shown,
  // except in a background tab.
  useEffect(() => {
    const timer = setInterval(() => { if (!document.hidden) load() }, POLL_MS)

    return () => clearInterval(timer)
  }, [load])

  // The builder's add-step panel asked for a new trigger.
  useEffect(() => {
    if (addRequest > 0) {
      setEditing(null)
      setFormError('')
      setForm(formFor('Webhook'))
    }
  }, [addRequest])

  const open = (trigger) => {
    setEditing(trigger)

    if (!trigger) setForm(formFor('Webhook'))
    else if (trigger.kind === 'Webhook') {
      setForm({ kind: 'Webhook', name: trigger.name, secretName: trigger.secretName ?? '', responseTimeoutSeconds: trigger.responseTimeoutSeconds ?? '', rateLimitPerMinute: String(trigger.rateLimitPerMinute), isEnabled: trigger.isEnabled, ...presetFormOf(trigger.config) })
    } else if (trigger.kind === 'Endpoint') setForm(endpointFormFromTrigger(trigger))
    else if (isPageKind(trigger.kind)) setForm(pageFormFromTrigger(trigger))
    else setForm(eventFormFromTrigger(trigger))

    setFormError('')
    // Without the permission to list secrets the name is typed.
    secretService.getAll().then(r => setSecretNames((r?.data?.data || r?.data || []).map(s => s.name))).catch(() => setSecretNames(null))
  }

  // A new trigger keeps its name when its kind changes; everything else starts over.
  const changeKind = (kind) => setForm(prev => ({ ...formFor(kind), name: prev.name }))

  const saveWebhook = async () => {
    const payload = triggerPayload(form)

    if (payload.error) return setFormError(payload.error)

    if (editing) {
      await workflowService.updateTrigger(editing.id, { ...payload.value, isEnabled: form.isEnabled })
    } else {
      const created = (await workflowService.createTrigger({ workflowId, kind: 'Webhook', ...payload.value, isEnabled: form.isEnabled }))?.data
      setToken({ ...created, signed: !!payload.value.secretName, preset: payload.value.config?.preset })
    }

    return true
  }

  const saveEvent = async () => {
    const payload = eventTriggerPayload(form)

    if (payload.error) return setFormError(payload.error)

    const { name, kind, isEnabled, rateLimitPerMinute, config } = payload.value

    if (editing) await workflowService.updateTrigger(editing.id, { name, isEnabled, rateLimitPerMinute, config })
    else await workflowService.createTrigger({ workflowId, name, kind, isEnabled, rateLimitPerMinute, config })

    return true
  }

  const savePage = async () => {
    const payload = pageTriggerPayload(form)

    if (payload.error) return setFormError(payload.error)

    const { name, kind, isEnabled, rateLimitPerMinute, responseTimeoutSeconds, config } = payload.value

    if (editing) {
      await workflowService.updateTrigger(editing.id, { name, isEnabled, rateLimitPerMinute, responseTimeoutSeconds, config })
    } else {
      const created = (await workflowService.createTrigger({ workflowId, name, kind, isEnabled, rateLimitPerMinute, responseTimeoutSeconds, config }))?.data
      setToken({ ...created, kind, title: config.title ?? name })
    }

    return true
  }

  const saveEndpoint = async () => {
    const payload = endpointTriggerPayload(form)

    if (payload.error) return setFormError(payload.error)

    const { name, kind, isEnabled, rateLimitPerMinute, responseTimeoutSeconds, secretName, config } = payload.value

    if (editing) await workflowService.updateTrigger(editing.id, { name, isEnabled, rateLimitPerMinute, responseTimeoutSeconds, secretName, config })
    else await workflowService.createTrigger({ workflowId, name, kind, isEnabled, rateLimitPerMinute, responseTimeoutSeconds, secretName, config })

    return true
  }

  // The OpenAPI document of every endpoint of the project, saved as a file.
  const downloadOpenApi = async () => {
    try {
      // The document is plain OpenAPI, not the usual { data } envelope; api.js already returns the body.
      const body = await workflowService.getEndpointsOpenApi()
      const spec = body?.openapi ? body : body?.data

      if (!spec?.openapi) throw new Error(t('triggers.endpoint.openApiFailed'))

      const blob = new Blob([JSON.stringify(spec, null, 2)], { type: 'application/json' })
      const link = document.createElement('a')

      link.href = URL.createObjectURL(blob)
      link.download = openApiFileName(projectSlug())
      link.click()
      setTimeout(() => URL.revokeObjectURL(link.href), 1000)
    } catch (err) {
      showError(getApiErrorMessage(err, t('triggers.endpoint.openApiFailed')))
    }
  }

  const copyOpenApiLink = async () => {
    await copyText(openApiUrl())
    setOpenApiCopied(true)
  }

  const save = async () => {
    setBusy(true)
    try {
      const saveKind = { Webhook: saveWebhook, Endpoint: saveEndpoint }[form.kind] ?? (isPageKind(form.kind) ? savePage : saveEvent)

      if (await saveKind()) {
        reportToTour('trigger saved')
        setForm(null)
        await load()
      }
    } catch (err) {
      setFormError(getApiErrorMessage(err, t('triggers.saveFailed')))
    } finally {
      setBusy(false)
    }
  }

  const runTest = async (name, request) => {
    setTest({ name })
    try {
      const result = (await workflowService.testTrigger({ workflowId, ...request }))?.data
      setTest({ name, result: result ?? { success: false, events: [] } })
    } catch (err) {
      setTest({ name, error: getApiErrorMessage(err, t('triggers.testFailed')) })
    }
  }

  // The form is tested as it stands, saved or not.
  const testForm = () => {
    const config = eventConfigFromForm(form)

    if (config.error) return setFormError(config.error)

    setFormError('')
    runTest(form.name || t(`triggers.kinds.${form.kind}`), { triggerId: editing?.id, kind: form.kind, config: config.value })
  }

  const testSaved = (trigger) => runTest(trigger.name, { triggerId: trigger.id, kind: trigger.kind, config: trigger.config })

  const setEnabled = async (trigger, isEnabled) => {
    try {
      await workflowService.updateTrigger(trigger.id, { isEnabled })
      await load()
    } catch (err) {
      showError(getApiErrorMessage(err, t('triggers.changeFailed')))
    }
  }

  const rotate = async (trigger) => {
    if (!(await showConfirm(t('triggers.rotateConfirm', { name: trigger.name }), isPageKind(trigger.kind) ? t('triggers.page.rotateTitle') : t('triggers.rotateTitle'), t('triggers.rotateAction'), t('common:actions.cancel')))) return

    try {
      const rotated = (await workflowService.rotateTrigger(trigger.id))?.data
      setToken({ ...rotated, kind: trigger.kind, signed: !!trigger.secretName, preset: trigger.config?.preset, title: trigger.config?.title ?? trigger.name })
    } catch (err) {
      showError(getApiErrorMessage(err, t('triggers.rotateFailed')))
    }
  }

  const resetState = async (trigger) => {
    if (!(await showConfirm(t('triggers.resetConfirm', { name: trigger.name }), t('triggers.resetTitle'), t('triggers.resetAction'), t('common:actions.cancel')))) return

    try {
      await workflowService.updateTrigger(trigger.id, { resetState: true })
      await load()
    } catch (err) {
      showError(getApiErrorMessage(err, t('triggers.resetFailed')))
    }
  }

  const remove = async (trigger) => {
    if (!(await showConfirm(t('triggers.deleteConfirm', { name: trigger.name }), t('triggers.deleteTitle'), t('common:actions.delete'), t('common:actions.cancel')))) return

    try {
      await workflowService.deleteTrigger(trigger.id)
      reportToTour('trigger deleted')
      await load()
    } catch (err) {
      showError(getApiErrorMessage(err, t('triggers.deleteFailed')))
    }
  }

  const set = (field, value) => setForm(prev => ({ ...prev, [field]: value }))
  const kindName = (kind) => t(`triggers.kinds.${kind}`)
  const title = form && (editing ? t('triggers.editTitleKind', { kind: kindName(form.kind) }) : t('triggers.addTitleKind', { kind: kindName(form.kind) }))

  return (
    <div className="wft">
      <div className="wft-head">
        <span className="wft-hint">{t('triggers.introAll')}</span>
        <div className="wft-head-actions">
          {triggers?.some(trigger => trigger.kind === 'Endpoint') && (
            <>
              <button className="dtl-btn dtl-btn--secondary dtl-btn--sm" data-tour="triggers.download-openapi" onClick={downloadOpenApi} title={t('triggers.endpoint.openApiHint')}><Icon name="download" size={16} /> {t('triggers.endpoint.downloadOpenApi')}</button>
              <button className="dtl-btn dtl-btn--secondary dtl-btn--sm" onClick={copyOpenApiLink} title={t('triggers.endpoint.openApiHint')}><Icon name={openApiCopied ? 'check' : 'link'} size={16} /> {openApiCopied ? t('common:actions.copied') : t('triggers.endpoint.copyOpenApiLink')}</button>
            </>
          )}
          <button className="dtl-btn dtl-btn--secondary dtl-btn--sm" data-tour="triggers.add" onClick={() => open(null)}><Icon name="add" size={16} /> {t('triggers.addTrigger')}</button>
        </div>
      </div>

      {error && <div className="error">{error}</div>}

      {triggers?.length > 0 && (
        <div className="mv-table-scroll">
          <table className="mv-table">
            <thead>
              <tr>
                <th>{t('triggers.columns.trigger')}</th>
                <th>{t('triggers.columns.source')}</th>
                <th className="mv-col-tight">{t('triggers.columns.limit')}</th>
                <th>{t('triggers.columns.state')}</th>
                <th className="mv-table-actions">{t('common:fields.actions')}</th>
              </tr>
            </thead>
            <tbody>
              {triggers.map(trigger => {
                const webhook = (trigger.kind ?? 'Webhook') === 'Webhook'
                const page = isPageKind(trigger.kind)
                const endpoint = trigger.kind === 'Endpoint'
                const address = webhook || page
                const called = address || endpoint

                return (
                  <tr key={trigger.id} className={'mv-table-row' + (trigger.isEnabled ? '' : ' tone-idle')}>
                    <td>
                      <span className="mv-table-primary">{trigger.name}</span>
                      <span className={'wft-kind wft-kind--' + (trigger.kind ?? 'Webhook').toLowerCase()}><Icon name={kindIcon(trigger.kind)} size={13} /> {kindName(trigger.kind ?? 'Webhook')}</span>
                    </td>
                    <td className="wft-source">
                      {webhook ? (
                        <span className="mv-table-muted">
                          {trigger.config?.preset ? <span>{t(`triggers.presets.${trigger.config.preset}`)}</span> : trigger.secretName ? <span title={t('triggers.secretTitle', { name: trigger.secretName })}>{t('triggers.columns.signed')}</span> : t('triggers.secretNone')}
                          {trigger.responseTimeoutSeconds ? ` · ${t('triggers.columns.waits')} ${t('common:time.units.sDecimal', { value: trigger.responseTimeoutSeconds })}` : ''}
                        </span>
                      ) : endpoint ? (
                        <span className="mv-table-muted" title={endpointSource(trigger)}>
                          <code>{endpointSource(trigger)}</code>
                          {' · '}{trigger.secretName ? t('triggers.endpoint.secured') : t('triggers.endpoint.open')}
                          {trigger.responseTimeoutSeconds ? ` · ${t('triggers.columns.waits')} ${t('common:time.units.sDecimal', { value: trigger.responseTimeoutSeconds })}` : ''}
                        </span>
                      ) : page ? (
                        <span className="mv-table-muted" title={pageSource(trigger)}>
                          {pageSource(trigger)}
                          {trigger.kind === 'Chat' && trigger.responseTimeoutSeconds ? ` · ${t('triggers.columns.waits')} ${t('common:time.units.sDecimal', { value: trigger.responseTimeoutSeconds })}` : ''}
                        </span>
                      ) : <span className="mv-table-muted" title={triggerSource(trigger)}>{triggerSource(trigger)}</span>}
                    </td>
                    <td className="mv-col-tight">{t('triggers.perMinute', { rate: trigger.rateLimitPerMinute })}</td>
                    <td><TriggerState trigger={trigger} /></td>
                    <td className="mv-table-actions">
                      <TableActions>
                        <ActionButton icon={trigger.isEnabled ? 'pause' : 'play_arrow'} data-tour="triggers.enable" title={trigger.isEnabled ? t('common:actions.disable') : t('common:actions.enable')} onClick={() => setEnabled(trigger, !trigger.isEnabled)} />
                        {address && <ActionButton icon="autorenew" data-tour="triggers.new-address" title={t('triggers.newAddress')} onClick={() => rotate(trigger)} />}
                        {!called && <ActionButton icon="science" title={t('triggers.test')} onClick={() => testSaved(trigger)} />}
                        {!called && <ActionButton icon="restart_alt" title={t('triggers.reset')} onClick={() => resetState(trigger)} />}
                        <ActionButton intent="edit" icon="edit" data-tour="triggers.edit" title={t('common:actions.edit')} onClick={() => open(trigger)} />
                        <ActionButton intent="danger" icon="delete" data-tour="triggers.delete" title={t('common:actions.delete')} onClick={() => remove(trigger)} />
                      </TableActions>
                    </td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        </div>
      )}
      {triggers?.length === 0 && <p className="wft-hint">{t('triggers.empty')}</p>}

      {form && (
        <ModalPortal>
        <div className="modal-overlay" onClick={e => { if (e.target === e.currentTarget && !busy) setForm(null) }}>
          <div className="modal-content wft-form" role="dialog" aria-modal="true" data-tour-scope="triggers.form" aria-label={title}>
            <div className="modal-header">
              <h2><Icon name={kindIcon(form.kind)} size={22} /> {title}</h2>
              <button className="modal-close-btn" onClick={() => setForm(null)} aria-label={t('common:actions.close')}><Icon name="close" size={20} /></button>
            </div>
            <div className="modal-body">
              {formError && <div className="wft-error" role="alert"><Icon name="error" size={16} /> {formError}</div>}

              {!editing && (
                <>
                  <label className="wft-label" htmlFor="wftKind"><InfoTip text={t(`triggers.kindHints.${form.kind}`)} />{t('triggers.chooseKind')}</label>
                  <Select id="wftKind" value={form.kind} onChange={e => changeKind(e.target.value)}>
                    {TRIGGER_KINDS.map(kind => <option key={kind} value={kind} data-icon={kindIcon(kind)} data-description={t(`triggers.kindHints.${kind}`)}>{kindName(kind)}</option>)}
                  </Select>
                </>
              )}

              <label className="wft-label" htmlFor="wftName">{t('triggers.name')}</label>
              <input id="wftName" className="form-input" value={form.name} onChange={e => set('name', e.target.value)} maxLength={100} autoComplete="off" />

              {form.kind === 'Webhook' ? (
                <>
                  <label className="wft-label" htmlFor="wftPreset">{form.preset && <InfoTip text={t(`triggers.presetHints.${form.preset}`)} />}{t('triggers.preset')}</label>
                  <Select id="wftPreset" value={form.preset} onChange={e => set('preset', e.target.value)}>
                    <option value="">{t('triggers.presets.none')}</option>
                    {WEBHOOK_PRESETS.map(p => <option key={p} value={p}>{t(`triggers.presets.${p}`)}</option>)}
                  </Select>

                  <label className="wft-label" htmlFor="wftSecret">{!form.preset && <InfoTip text={t('triggers.secretHint')} />}{form.preset ? t(`triggers.presetSecrets.${form.preset}`) : t('triggers.secret')}</label>
                  <SecretPicker id="wftSecret" value={form.secretName} onChange={v => set('secretName', v)} names={secretNames}
                    onNamesChange={setSecretNames} emptyLabel={t('triggers.secretNone')} placeholder={t('triggers.secretPlaceholder')}
                    suggestedName={form.preset ? `${form.preset}-webhook-secret` : 'webhook-secret'} />

                  {form.preset === 'meta' && (
                    <>
                      <label className="wft-label" htmlFor="wftVerifyToken">{t('triggers.verifyTokenSecret')}</label>
                      <SecretPicker id="wftVerifyToken" value={form.verifyTokenSecret} onChange={v => set('verifyTokenSecret', v)} names={secretNames}
                        onNamesChange={setSecretNames} emptyLabel="—" placeholder={t('triggers.secretPlaceholder')} suggestedName="meta-verify-token" />
                    </>
                  )}

                  {form.preset && (
                    <>
                      <label className="wft-label" htmlFor="wftEvents"><InfoTip text={t('triggers.presetEventsHint')} />{t('triggers.presetEvents')}</label>
                      <input id="wftEvents" className="form-input" value={form.events} onChange={e => set('events', e.target.value)} placeholder={t(`triggers.presetEventsPlaceholder.${form.preset}`)} autoComplete="off" />
                    </>
                  )}

                  <div className="wft-row">
                    {!form.preset ? (
                      <div>
                        <label className="wft-label" htmlFor="wftWait"><InfoTip text={t('triggers.waitHint')} />{t('triggers.wait')}</label>
                        <input id="wftWait" className="form-input" type="number" min={1} max={60} value={form.responseTimeoutSeconds} onChange={e => set('responseTimeoutSeconds', e.target.value)} placeholder={t('triggers.waitPlaceholder')} />
                      </div>
                    ) : <div />}
                    <div>
                      <label className="wft-label" htmlFor="wftRate">{t('triggers.rate')}</label>
                      <input id="wftRate" className="form-input" type="number" min={1} max={10000} value={form.rateLimitPerMinute} onChange={e => set('rateLimitPerMinute', e.target.value)} />
                    </div>
                  </div>
                </>
              ) : form.kind === 'Endpoint' ? (
                <EndpointTriggerFields form={form} set={set} secretNames={secretNames} />
              ) : isPageKind(form.kind) ? (
                <PageTriggerFields form={form} set={set} />
              ) : (
                <EventTriggerFields form={form} set={set} secretNames={secretNames} workflowId={workflowId} />
              )}

              <label className="wft-check mv-switch"><input type="checkbox" checked={form.isEnabled} onChange={e => set('isEnabled', e.target.checked)} /> {t('common:values.enabled')}</label>
              {!editing && hasAddress(form.kind) && <span className="wft-hint">{t('triggers.addressOnce')}</span>}
            </div>
            <div className="modal-footer">
              {!isCalled(form.kind) && (
                <button className="wfd-btn wft-test-btn" data-tour="triggers.test" onClick={testForm} disabled={busy}><Icon name="science" size={16} /> {t('triggers.test')}</button>
              )}
              <button className="wfd-btn" onClick={() => setForm(null)} disabled={busy}>{t('common:actions.cancel')}</button>
              <button className="wfd-btn wfd-btn-primary" data-tour="triggers.save" onClick={save} disabled={busy}>{busy ? t('common:state.saving') : editing ? t('common:actions.save') : t('common:actions.add')}</button>
            </div>
          </div>
        </div>
        </ModalPortal>
      )}

      {token && <TokenDialog token={token} onClose={() => setToken(null)} />}
      {test && <TestDialog test={test} onClose={() => setTest(null)} />}
    </div>
  )
}

WorkflowTriggers.propTypes = {
  workflowId: PropTypes.string.isRequired,
  addRequest: PropTypes.number,
  showConfirm: PropTypes.func.isRequired,
  showError: PropTypes.func.isRequired,
}

export default WorkflowTriggers
