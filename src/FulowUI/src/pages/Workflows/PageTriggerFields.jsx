import { useEffect, useState } from 'react'
import PropTypes from 'prop-types'
import { useParams } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import workflowService from '../../services/workflowService'
import { CHAT_FIELDS, PAGE_TEXTS } from './pageTriggers'
import { layoutSummary } from './formLayout'
import FormLayoutDesigner from './FormLayoutDesigner'
import './FormLayoutDesigner.css'

/**
 * The input schema of the workflow the trigger belongs to, read once for the layout designer, and a way to save a new
 * one: published, and in the workflow's unpublished draft too when it has one, so publishing the draft keeps it.
 */
function useInputSchema(workflowId) {
  const [schema, setSchema] = useState(undefined)
  const [hasDraft, setHasDraft] = useState(false)

  useEffect(() => {
    let alive = true

    if (!workflowId) return undefined

    workflowService.getById(workflowId)
      .then(response => {
        if (!alive) return
        setSchema(response?.data?.inputSchema ?? null)
        setHasDraft(!!response?.data?.draft)
      })
      .catch(() => { if (alive) setSchema(null) })

    return () => { alive = false }
  }, [workflowId])

  const saveSchema = async (inputSchema) => {
    await workflowService.update(workflowId, { inputSchema })
    if (hasDraft) await workflowService.update(workflowId, { inputSchema, publish: false })
    setSchema(inputSchema)
  }

  return { schema, saveSchema }
}

/** A form's layout and whether it shows the run's result. */
function FormDesignFields({ form, set }) {
  const { t } = useTranslation('formDesigner')
  const { id } = useParams()
  const { schema, saveSchema } = useInputSchema(id)
  const [open, setOpen] = useState(false)
  const summary = layoutSummary(form.layout)

  return (
    <>
      <span className="wft-label"><InfoTip text={t('hints.layout')} />{t('layout')}</span>
      <div className="fld-summary">
        <Icon name="dashboard_customize" size={20} />
        <span className="fld-summary-text">
          {form.layout ? t('summary', { steps: summary.steps, sections: summary.sections, fields: summary.fields }) : t('noLayout')}
        </span>
        <button type="button" className="dtl-btn dtl-btn--secondary dtl-btn--sm" data-tour="triggers.design-form" onClick={() => setOpen(true)} disabled={schema === undefined}>
          <Icon name="edit" size={14} /> {t('design')}
        </button>
      </div>

      <label className="wft-check mv-switch">
        <input type="checkbox" checked={form.waitForResult === true} onChange={e => set('waitForResult', e.target.checked)} />
        <InfoTip text={t('hints.waitForResult')} />{t('waitForResult')}
      </label>

      {form.waitForResult === true && (
        <div className="wft-row">
          <div>
            <label className="wft-label" htmlFor="wftPageResultPath"><InfoTip text={t('hints.resultPath')} />{t('resultPath')}</label>
            <input id="wftPageResultPath" className="form-input" value={form.resultPath} onChange={e => set('resultPath', e.target.value)} placeholder="summary.text" maxLength={200} autoComplete="off" spellCheck={false} />
          </div>
          <div>
            <label className="wft-label" htmlFor="wftPageFormWait"><InfoTip text={t('hints.wait')} />{t('wait')}</label>
            <input id="wftPageFormWait" className="form-input" type="number" min={1} max={60} value={form.responseTimeoutSeconds} onChange={e => set('responseTimeoutSeconds', e.target.value)} placeholder="30" />
          </div>
        </div>
      )}

      {open && (
        <FormLayoutDesigner
          schema={schema ?? undefined}
          value={form.layout}
          onClose={() => setOpen(false)}
          onSave={layout => { set('layout', layout); setOpen(false) }}
          onSchemaChange={id ? saveSchema : null}
        />
      )}
    </>
  )
}

FormDesignFields.propTypes = { form: PropTypes.object.isRequired, set: PropTypes.func.isRequired }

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

      {form.kind === 'Form' && <FormDesignFields form={form} set={set} />}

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
