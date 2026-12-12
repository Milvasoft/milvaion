import { useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import Select from '../../components/Select'
import { copyText } from '../../utils/clipboard'
import { ENDPOINT_METHODS, endpointCurl, endpointPathError, endpointUrl, normalizePath } from './endpointTriggers'

/** The settings of an endpoint trigger: method, path, key, and how the answer is made; with the address and a curl call. */
function EndpointTriggerFields({ form, set, secretNames }) {
  const { t } = useTranslation('workflows')
  const [copied, setCopied] = useState(false)
  const path = normalizePath(form.path)
  const url = path && !endpointPathError(path) ? endpointUrl(path) : ''
  const curl = url ? endpointCurl({ url, method: form.method, secured: !!form.secretName?.trim() }) : ''

  const copy = async () => {
    await copyText(curl)
    setCopied(true)
  }

  return (
    <>
      <div className="wft-row wft-row--method">
        <div>
          <label className="wft-label" htmlFor="wftEndpointMethod"><InfoTip text={t('triggers.endpoint.hints.method')} />{t('triggers.endpoint.method')}</label>
          <Select id="wftEndpointMethod" value={form.method} onChange={e => set('method', e.target.value)}>
            {ENDPOINT_METHODS.map(m => <option key={m} value={m}>{m}</option>)}
          </Select>
        </div>
        <div>
          <label className="wft-label" htmlFor="wftEndpointPath"><InfoTip text={t('triggers.endpoint.hints.path')} />{t('triggers.endpoint.path')}</label>
          <input id="wftEndpointPath" className="form-input" value={form.path} onChange={e => set('path', e.target.value)} placeholder="orders/{id}" maxLength={200} autoComplete="off" spellCheck={false} />
        </div>
      </div>

      <label className="wft-label" htmlFor="wftEndpointSummary"><InfoTip text={t('triggers.endpoint.hints.summary')} />{t('triggers.endpoint.summary')}</label>
      <input id="wftEndpointSummary" className="form-input" value={form.summary} onChange={e => set('summary', e.target.value)} maxLength={200} autoComplete="off" />

      <label className="wft-label" htmlFor="wftEndpointSecret"><InfoTip text={t('triggers.endpoint.hints.secret')} />{t('triggers.endpoint.secret')}</label>
      {secretNames ? (
        <Select id="wftEndpointSecret" value={form.secretName} onChange={e => set('secretName', e.target.value)}>
          <option value="">{t('triggers.endpoint.secretNone')}</option>
          {secretNames.map(name => <option key={name} value={name}>{name}</option>)}
        </Select>
      ) : (
        <input id="wftEndpointSecret" className="form-input" value={form.secretName} onChange={e => set('secretName', e.target.value)} placeholder={t('triggers.secretPlaceholder')} autoComplete="off" />
      )}

      <div className="wft-row">
        <div>
          <label className="wft-label" htmlFor="wftEndpointResponse"><InfoTip text={t('triggers.endpoint.hints.responseField')} />{t('triggers.endpoint.responseField')}</label>
          <input id="wftEndpointResponse" className="form-input" value={form.responseField} onChange={e => set('responseField', e.target.value)} placeholder={t('triggers.endpoint.responseFieldPlaceholder')} maxLength={64} autoComplete="off" spellCheck={false} />
        </div>
        <div>
          <label className="wft-label" htmlFor="wftEndpointWait"><InfoTip text={t('triggers.endpoint.hints.wait')} />{t('triggers.endpoint.wait')}</label>
          <input id="wftEndpointWait" className="form-input" type="number" min={1} max={60} value={form.responseTimeoutSeconds} onChange={e => set('responseTimeoutSeconds', e.target.value)} placeholder="30" />
        </div>
      </div>

      <label className="wft-label" htmlFor="wftEndpointRate"><InfoTip text={t('triggers.endpoint.hints.rate')} />{t('triggers.rate')}</label>
      <input id="wftEndpointRate" className="form-input" type="number" min={1} max={10000} value={form.rateLimitPerMinute} onChange={e => set('rateLimitPerMinute', e.target.value)} />

      {curl && (
        <div className="wft-endpoint-call">
          <span className="wft-label"><InfoTip text={t('triggers.endpoint.hints.call')} />{t('triggers.endpoint.call')}</span>
          <pre className="wft-example">{curl}</pre>
          <button type="button" className="dtl-btn dtl-btn--secondary dtl-btn--sm wft-copy-snippet" onClick={copy}>
            <Icon name={copied ? 'check' : 'content_copy'} size={14} /> {copied ? t('common:actions.copied') : t('triggers.endpoint.copyCurl')}
          </button>
        </div>
      )}
    </>
  )
}

EndpointTriggerFields.propTypes = { form: PropTypes.object.isRequired, set: PropTypes.func.isRequired, secretNames: PropTypes.array }

export default EndpointTriggerFields
