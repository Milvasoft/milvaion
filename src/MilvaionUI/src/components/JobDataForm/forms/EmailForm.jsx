import { useId, useRef, useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../../Icon'
import { getAt, schemaAt, setAt } from '../jobDataModel'
import { ChipInput, CodeField, Field, FieldGrid, KeyValueEditor, Section, Segmented, SuggestInput, Switch, TextArea, TextInput } from '../fields'
import { EnumOrText, Note, OtherSettings } from './workerFormParts'
import {
  COMMON_CONTENT_TYPES, base64OfDataUrl, base64Size, contentIdOf, contentTypeOf, enumOf, formatBytes, isBase64,
  isEmailAddress, matchOption,
} from './workerFormUtils'

const DRAWN = [
  'configName', 'to', 'cc', 'bcc', 'subject', 'body', 'isHtml', 'fromEmail', 'fromName', 'replyTo', 'priority',
  'attachments', 'customHeaders', 'requestReadReceipt', 'requestDeliveryReceipt',
]
const PRIORITIES = ['Low', 'Normal', 'High']
const PRIORITY_ICONS = { Low: 'south', Normal: 'remove', High: 'priority_high' }
const LARGE_ATTACHMENT = 5 * 1024 * 1024
const HEADER_SUGGESTIONS = ['List-Unsubscribe', 'List-Unsubscribe-Post', 'X-Entity-Ref-ID', 'X-Priority', 'X-Mailer', 'Auto-Submitted', 'Precedence']

const listOf = (v) => (Array.isArray(v) ? v.map(String) : typeof v === 'string' && v ? [v] : undefined)

/** One attachment card: a local file read into base64, or base64 pasted by hand. */
function AttachmentCard({ item, index, onChange, onRemove, disabled }) {
  const { t } = useTranslation('workerForms')
  const fileRef = useRef(null)
  const [reading, setReading] = useState(false)
  const [readError, setReadError] = useState(null)
  const [showRaw, setShowRaw] = useState(false)
  const id = useId()

  const get = (name) => getAt(item, name)
  const set = (name, value) => onChange(setAt(item, name, value))

  const fileName = get('fileName')
  const content = get('contentBase64')
  const contentText = typeof content === 'string' ? content : ''
  const size = base64Size(contentText)
  const inline = get('isInline') === true
  const badBase64 = contentText !== '' && !isBase64(contentText)
  const stored = typeof get('file') === 'string' ? get('file') : ''
  const storedName = stored.startsWith('milvaion://') ? decodeURIComponent(stored.split('/').pop() || '') : ''

  const pickFile = (file) => {
    if (!file) return
    setReading(true)
    setReadError(null)
    const reader = new FileReader()
    reader.onload = () => {
      setReading(false)
      let next = setAt(item, 'contentBase64', base64OfDataUrl(reader.result))
      next = setAt(next, 'fileName', file.name)
      next = setAt(next, 'contentType', file.type || contentTypeOf(file.name))
      if (getAt(next, 'isInline') === true && !getAt(next, 'contentId')) next = setAt(next, 'contentId', contentIdOf(file.name))
      onChange(next)
    }
    reader.onerror = () => {
      setReading(false)
      setReadError(t('mail.readFailed'))
    }
    reader.readAsDataURL(file)
  }

  const isImage = String(get('contentType') ?? contentTypeOf(fileName) ?? '').startsWith('image/')

  return (
    <div className="mailf-att">
      <div className="mailf-att-head">
        <span className="mailf-att-icon"><Icon name={isImage ? 'image' : 'description'} size={18} /></span>
        <div className="mailf-att-title">
          <strong>{fileName || storedName || t('mail.attachmentN', { n: index + 1 })}</strong>
          <small>
            {reading ? t('mail.reading') : size > 0 ? formatBytes(size) : stored ? t('mail.fromStoredFile') : t('mail.noContent')}
            {get('contentType') ? ` · ${get('contentType')}` : ''}
          </small>
        </div>
        {!disabled && (
          <>
            <input ref={fileRef} type="file" className="mailf-file" tabIndex={-1} aria-hidden="true" onChange={(e) => { pickFile(e.target.files?.[0]); e.target.value = '' }} />
            <button type="button" className="btn btn-secondary btn-sm" onClick={() => fileRef.current?.click()}>
              <Icon name="upload_file" size={16} />{size > 0 ? t('mail.replaceFile') : t('mail.chooseFile')}
            </button>
            <button type="button" className="jdf-icon-btn" onClick={onRemove} title={t('mail.removeAttachment')} aria-label={t('mail.removeAttachment')}>
              <Icon name="delete" size={16} />
            </button>
          </>
        )}
      </div>
      {readError && <small className="jdf-error">{readError}</small>}
      {size > LARGE_ATTACHMENT && <Note tone="warning">{t('mail.largeAttachment', { size: formatBytes(size) })}</Note>}

      <FieldGrid>
        <Field label={t('mail.fileName')} required={!stored} htmlFor={`${id}-name`}>
          <TextInput id={`${id}-name`} value={typeof fileName === 'string' ? fileName : undefined} onChange={(v) => set('fileName', v)} placeholder="report.pdf" disabled={disabled} />
        </Field>
        <Field label={t('mail.contentType')} htmlFor={`${id}-type`} hint={t('mail.contentTypeHint')}>
          <SuggestInput id={`${id}-type`} value={get('contentType') ?? ''} onChange={(v) => set('contentType', v || undefined)} suggestions={COMMON_CONTENT_TYPES} placeholder={contentTypeOf(fileName) ?? 'application/pdf'} disabled={disabled} ariaLabel={t('mail.contentType')} />
        </Field>
      </FieldGrid>

      <Field label={t('mail.storedFile')} htmlFor={`${id}-file`} hint={t('mail.storedFileHint', { example: '{{ steps.export.result.ref }}' })}>
        <TextInput id={`${id}-file`} value={stored || undefined} onChange={(v) => set('file', v || undefined)} placeholder="{{ steps.export.result.ref }}" disabled={disabled} mono />
      </Field>

      <div className="mailf-att-inline">
        <Switch
          checked={inline}
          onChange={(v) => {
            let next = setAt(item, 'isInline', v ? true : undefined)
            if (v && !getAt(next, 'contentId')) next = setAt(next, 'contentId', contentIdOf(fileName))
            onChange(next)
          }}
          label={t('mail.inline')}
          hint={t('mail.inlineHint')}
          disabled={disabled}
        />
        {(inline || get('contentId')) && (
          <Field label={t('mail.contentId')} htmlFor={`${id}-cid`} hint={get('contentId') ? t('mail.contentIdUse', { tag: `<img src="cid:${get('contentId')}">` }) : undefined}>
            <TextInput id={`${id}-cid`} value={get('contentId')} onChange={(v) => set('contentId', v)} placeholder="logo" disabled={disabled} mono />
          </Field>
        )}
      </div>

      <button type="button" className="wkf-link" onClick={() => setShowRaw(v => !v)} aria-expanded={showRaw || badBase64}>
        <Icon name={showRaw ? 'expand_less' : 'expand_more'} size={16} />
        {showRaw ? t('mail.hideBase64') : t('mail.editBase64')}
      </button>
      {(showRaw || badBase64) && (
        <Field label={t('mail.base64')} required htmlFor={`${id}-b64`} hint={t('mail.base64Hint')}>
          <TextArea id={`${id}-b64`} value={contentText || undefined} onChange={(v) => set('contentBase64', v)} rows={4} disabled={disabled} placeholder="JVBERi0xLjQK..." />
          {badBase64 && <small className="jdf-error">{t('mail.notBase64')}</small>}
        </Field>
      )}
    </div>
  )
}

AttachmentCard.propTypes = {
  item: PropTypes.object.isRequired,
  index: PropTypes.number.isRequired,
  onChange: PropTypes.func.isRequired,
  onRemove: PropTypes.func.isRequired,
  disabled: PropTypes.bool,
}

/**
 * Job data form of the e-mail worker, laid out like a mail composer: recipients as chips, sender details folded away,
 * subject, an HTML or plain text body with a safe preview, attachments read from local files, and the rarely used
 * headers and receipts under Advanced.
 */
function EmailForm({ schema, data, onChange, disabled = false }) {
  const { t } = useTranslation('workerForms')
  const ids = { config: useId(), to: useId(), cc: useId(), bcc: useId(), subject: useId(), body: useId(), fromName: useId(), fromEmail: useId(), replyTo: useId() }
  const [showCc, setShowCc] = useState(false)
  const [showBcc, setShowBcc] = useState(false)
  const [preview, setPreview] = useState(false)

  const set = (name, value) => onChange(setAt(data, name, value))
  const validate = (v) => (isEmailAddress(v) ? null : t('mail.invalidAddress', { value: v }))

  const configs = enumOf(schema, 'configName')
  const enumPriorities = enumOf(schema, 'priority')
  const priorities = enumPriorities.length > 0 ? enumPriorities : PRIORITIES
  const priority = matchOption(getAt(data, 'priority'), priorities, schemaAt(schema, 'priority')?.default ?? 'Normal')

  const to = listOf(getAt(data, 'to'))
  const cc = listOf(getAt(data, 'cc'))
  const bcc = listOf(getAt(data, 'bcc'))
  const ccOpen = showCc || (cc?.length ?? 0) > 0
  const bccOpen = showBcc || (bcc?.length ?? 0) > 0

  const isHtml = getAt(data, 'isHtml') === true
  const body = getAt(data, 'body')
  const bodyText = typeof body === 'string' ? body : undefined

  const fromName = getAt(data, 'fromName')
  const fromEmail = getAt(data, 'fromEmail')
  const replyTo = getAt(data, 'replyTo')
  const senderSet = !!(fromName || fromEmail || replyTo)

  const attachmentsRaw = getAt(data, 'attachments')
  const attachments = Array.isArray(attachmentsRaw) ? attachmentsRaw : []
  const headers = getAt(data, 'customHeaders')
  const readReceipt = getAt(data, 'requestReadReceipt') === true
  const deliveryReceipt = getAt(data, 'requestDeliveryReceipt') === true
  const advancedSet = readReceipt || deliveryReceipt || (headers && Object.keys(headers).length > 0)

  const setAttachments = (list) => set('attachments', list.length > 0 ? list : undefined)
  const senderSummary = [fromName, fromEmail && `<${fromEmail}>`].filter(Boolean).join(' ')

  return (
    <div className="mailf">
      <div className="mailf-top">
        <Field label={t('mail.smtp')} htmlFor={ids.config} hint={configs.length === 0 ? t('mail.smtpFreeHint') : undefined}>
          <EnumOrText
            id={ids.config}
            options={configs}
            value={getAt(data, 'configName')}
            onChange={(v) => set('configName', v)}
            placeholder={t('mail.defaultConfig')}
            disabled={disabled}
            ariaLabel={t('mail.smtp')}
          />
        </Field>
        <Field label={t('mail.priority')}>
          <Segmented
            value={priority}
            onChange={(v) => set('priority', v)}
            options={priorities.map(p => ({ value: p, label: t(`mail.priorities.${p}`, { defaultValue: p }), icon: PRIORITY_ICONS[p] }))}
            disabled={disabled}
            ariaLabel={t('mail.priority')}
          />
        </Field>
      </div>

      <div className="mailf-composer">
        <div className="mailf-row">
          <label className="mailf-row-label" htmlFor={ids.to}>{t('mail.to')}<span className="required"> *</span></label>
          <div className="mailf-row-input">
            <ChipInput id={ids.to} value={to} onChange={(v) => set('to', v)} placeholder={t('mail.recipientsPlaceholder')} validate={validate} disabled={disabled} />
          </div>
          {(!ccOpen || !bccOpen) && !disabled && (
            <div className="mailf-row-toggles">
              {!ccOpen && <button type="button" className="mailf-toggle" onClick={() => setShowCc(true)}>{t('mail.cc')}</button>}
              {!bccOpen && <button type="button" className="mailf-toggle" onClick={() => setShowBcc(true)}>{t('mail.bcc')}</button>}
            </div>
          )}
        </div>
        {ccOpen && (
          <div className="mailf-row">
            <label className="mailf-row-label" htmlFor={ids.cc}>{t('mail.cc')}</label>
            <div className="mailf-row-input">
              <ChipInput id={ids.cc} value={cc} onChange={(v) => set('cc', v)} placeholder={t('mail.recipientsPlaceholder')} validate={validate} disabled={disabled} />
            </div>
          </div>
        )}
        {bccOpen && (
          <div className="mailf-row">
            <label className="mailf-row-label" htmlFor={ids.bcc} title={t('mail.bccHint')}>{t('mail.bcc')}</label>
            <div className="mailf-row-input">
              <ChipInput id={ids.bcc} value={bcc} onChange={(v) => set('bcc', v)} placeholder={t('mail.bccHint')} validate={validate} disabled={disabled} />
            </div>
          </div>
        )}
        <div className="mailf-row">
          <label className="mailf-row-label" htmlFor={ids.subject}>{t('mail.subject')}<span className="required"> *</span></label>
          <div className="mailf-row-input mailf-subject">
            <TextInput id={ids.subject} value={typeof getAt(data, 'subject') === 'string' ? getAt(data, 'subject') : undefined} onChange={(v) => set('subject', v)} placeholder={t('mail.subjectPlaceholder')} disabled={disabled} />
          </div>
        </div>

        <div className="mailf-body">
          <div className="mailf-body-bar">
            <Segmented
              size="sm"
              value={isHtml ? 'html' : 'text'}
              onChange={(v) => { set('isHtml', v === 'html'); if (v !== 'html') setPreview(false) }}
              options={[{ value: 'html', label: t('mail.html'), icon: 'code' }, { value: 'text', label: t('mail.plain'), icon: 'notes' }]}
              disabled={disabled}
              ariaLabel={t('mail.format')}
            />
            {isHtml && (
              <Segmented
                size="sm"
                value={preview ? 'preview' : 'edit'}
                onChange={(v) => setPreview(v === 'preview')}
                options={[{ value: 'edit', label: t('mail.edit'), icon: 'edit' }, { value: 'preview', label: t('mail.preview'), icon: 'visibility' }]}
                ariaLabel={t('mail.preview')}
              />
            )}
            <span className="mailf-body-label">{t('mail.body')}<span className="required"> *</span></span>
          </div>
          {isHtml && preview ? (
            <div className="mailf-preview">
              {bodyText ? (
                <iframe title={t('mail.previewTitle')} sandbox="" srcDoc={bodyText} className="mailf-preview-frame" />
              ) : (
                <div className="mailf-preview-empty">{t('mail.previewEmpty')}</div>
              )}
              <small className="jdf-hint">{t('mail.previewNote')}</small>
            </div>
          ) : isHtml ? (
            <CodeField id={ids.body} value={bodyText} onChange={(v) => set('body', v)} kind="html" disabled={disabled} ariaLabel={t('mail.body')} minHeight={240} />
          ) : (
            <TextArea id={ids.body} value={bodyText} onChange={(v) => set('body', v)} rows={10} placeholder={t('mail.bodyPlaceholder')} disabled={disabled} />
          )}
        </div>
      </div>

      <Section title={t('mail.sender')} icon="person" defaultOpen={false} hint={senderSet ? senderSummary || replyTo : t('mail.senderHint')} badge={senderSet ? <span className="jdf-set-dot" /> : null}>
        <FieldGrid>
          <Field label={t('mail.fromName')} htmlFor={ids.fromName} hint={t('mail.overridesDefault')}>
            <TextInput id={ids.fromName} value={typeof fromName === 'string' ? fromName : undefined} onChange={(v) => set('fromName', v)} placeholder="Milvaion" disabled={disabled} />
          </Field>
          <Field label={t('mail.fromEmail')} htmlFor={ids.fromEmail} hint={t('mail.overridesDefault')}>
            <TextInput id={ids.fromEmail} type="email" value={typeof fromEmail === 'string' ? fromEmail : undefined} onChange={(v) => set('fromEmail', v)} placeholder="noreply@example.com" disabled={disabled} />
            {fromEmail && !isEmailAddress(fromEmail) && <small className="jdf-error">{t('mail.invalidAddress', { value: fromEmail })}</small>}
          </Field>
          <Field label={t('mail.replyTo')} htmlFor={ids.replyTo} hint={t('mail.replyToHint')}>
            <TextInput id={ids.replyTo} type="email" value={typeof replyTo === 'string' ? replyTo : undefined} onChange={(v) => set('replyTo', v)} placeholder="support@example.com" disabled={disabled} />
            {replyTo && !isEmailAddress(replyTo) && <small className="jdf-error">{t('mail.invalidAddress', { value: replyTo })}</small>}
          </Field>
        </FieldGrid>
      </Section>

      <Section
        title={t('mail.attachments')}
        icon="attach_file"
        defaultOpen={attachments.length > 0}
        hint={t('mail.attachmentsHint')}
        badge={attachments.length > 0 ? <span className="jdf-tab-count">{attachments.length}</span> : null}
      >
        {attachments.map((item, index) => (
          <AttachmentCard
            key={index}
            item={item && typeof item === 'object' ? item : {}}
            index={index}
            disabled={disabled}
            onChange={(next) => setAttachments(attachments.map((a, i) => (i === index ? next : a)))}
            onRemove={() => setAttachments(attachments.filter((_, i) => i !== index))}
          />
        ))}
        {!disabled && (
          <button type="button" className="jdf-add" onClick={() => setAttachments([...attachments, {}])}>
            <Icon name="add" size={16} />{t('mail.addAttachment')}
          </button>
        )}
        <small className="jdf-hint">{t('mail.attachmentsNote')}</small>
      </Section>

      <Section title={t('mail.advanced')} icon="settings" defaultOpen={!!advancedSet} hint={t('mail.advancedHint')}>
        <Field label={t('mail.headers')} hint={t('mail.headersHint')}>
          <KeyValueEditor
            value={headers && typeof headers === 'object' && !Array.isArray(headers) ? headers : undefined}
            onChange={(v) => set('customHeaders', v)}
            keyPlaceholder={t('mail.headerName')}
            valuePlaceholder={t('mail.headerValue')}
            suggestions={HEADER_SUGGESTIONS}
            disabled={disabled}
          />
        </Field>
        <FieldGrid>
          <Switch checked={readReceipt} onChange={(v) => set('requestReadReceipt', v ? true : undefined)} label={t('mail.readReceipt')} hint={t('mail.readReceiptHint')} disabled={disabled} />
          <Switch checked={deliveryReceipt} onChange={(v) => set('requestDeliveryReceipt', v ? true : undefined)} label={t('mail.deliveryReceipt')} hint={t('mail.deliveryReceiptHint')} disabled={disabled} />
        </FieldGrid>
      </Section>

      <OtherSettings schema={schema} data={data} onChange={onChange} disabled={disabled} drawn={DRAWN} />
    </div>
  )
}

EmailForm.propTypes = {
  schema: PropTypes.object.isRequired,
  data: PropTypes.object.isRequired,
  onChange: PropTypes.func.isRequired,
  disabled: PropTypes.bool,
}

export default EmailForm
