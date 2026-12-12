import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import InfoTip from '../../components/InfoTip'
import { CHAT_FIELDS, PAGE_TEXTS } from './pageTriggers'

/** Texts that take more than a line. */
const LONG = new Set(['description', 'successMessage', 'welcome'])

/** The settings of a form or chat trigger: the texts of the page, the chat's input fields and the sites allowed. */
function PageTriggerFields({ form, set }) {
  const { t } = useTranslation('workflows')
  const chat = form.kind === 'Chat'

  return (
    <>
      {Object.entries(PAGE_TEXTS[form.kind] ?? {}).map(([key, max]) => {
        const id = `wftPage-${key}`
        const props = { id, className: 'form-input', value: form[key], onChange: e => set(key, e.target.value), maxLength: max, placeholder: t(`triggers.page.placeholders.${key}`) }

        return (
          <div key={key} className="wft-page-field">
            <label className="wft-label" htmlFor={id}><InfoTip text={t(`triggers.page.hints.${key}`)} />{t(`triggers.page.${key}`)}</label>
            {LONG.has(key) ? <textarea {...props} rows={3} /> : <input {...props} autoComplete="off" />}
          </div>
        )
      })}

      {chat && (
        <div className="wft-row wft-row--3">
          {Object.entries(CHAT_FIELDS).map(([key, fallback]) => (
            <div key={key}>
              <label className="wft-label" htmlFor={`wftPage-${key}`}><InfoTip text={t(`triggers.page.hints.${key}`)} />{t(`triggers.page.${key}`)}</label>
              <input id={`wftPage-${key}`} className="form-input" value={form[key]} onChange={e => set(key, e.target.value)} placeholder={fallback} maxLength={64} autoComplete="off" spellCheck={false} />
            </div>
          ))}
        </div>
      )}

      <label className="wft-label" htmlFor="wftPageOrigins"><InfoTip text={t('triggers.page.hints.allowedOrigins')} />{t('triggers.page.allowedOrigins')}</label>
      <textarea id="wftPageOrigins" className="form-input" rows={2} value={form.allowedOrigins} onChange={e => set('allowedOrigins', e.target.value)} placeholder="https://example.com" spellCheck={false} />

      <div className="wft-row">
        {chat ? (
          <div>
            <label className="wft-label" htmlFor="wftPageWait"><InfoTip text={t('triggers.page.hints.wait')} />{t('triggers.page.wait')}</label>
            <input id="wftPageWait" className="form-input" type="number" min={1} max={60} value={form.responseTimeoutSeconds} onChange={e => set('responseTimeoutSeconds', e.target.value)} placeholder="60" />
          </div>
        ) : <div />}
        <div>
          <label className="wft-label" htmlFor="wftPageRate"><InfoTip text={t('triggers.page.hints.rate')} />{t('triggers.rate')}</label>
          <input id="wftPageRate" className="form-input" type="number" min={1} max={10000} value={form.rateLimitPerMinute} onChange={e => set('rateLimitPerMinute', e.target.value)} />
        </div>
      </div>
    </>
  )
}

PageTriggerFields.propTypes = { form: PropTypes.object.isRequired, set: PropTypes.func.isRequired }

export default PageTriggerFields
