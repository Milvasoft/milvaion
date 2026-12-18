import { useEffect, useState } from 'react'
import { Trans, useTranslation } from 'react-i18next'
import Icon from '../../../components/Icon'
import InfoTip from '../../../components/InfoTip'
import roleService from '../../../services/roleService'
import notificationChannelService from '../../../services/notificationChannelService'
import { TemplateInput } from './ExpressionField'
import InputSchemaEditor from './InputSchemaEditor'
import { MAX_EVENT_WAIT_SECONDS, approvalNobody } from './workflowDoc'
import { addName, formFromText, formText, sameForm } from '../approvals'
import { formatSpan } from '../workflowEvents'

// Loaded once per page: the lists rarely change while a workflow is edited. A user who may not
// list them types the names.
let rolesRequest = null
let channelsRequest = null

const loadRoles = () => (rolesRequest ??= roleService.getAll({ rowCount: 1000 })
  .then(r => (r?.data ?? []).map(role => role.name).filter(Boolean))
  .catch(() => []))

const loadChannels = () => (channelsRequest ??= notificationChannelService.getAll()
  .then(r => (r?.data?.channels ?? []).map(c => ({ name: c.name, enabled: c.enabled, global: c.projectId == null })))
  .catch(() => []))

// Names of the controls for guided tours (data-tour; see klavoz.map.json).
const ROLE_TOURS = { name: 'approval.role', add: 'approval.add-role', remove: 'approval.remove-role' }
const CHANNEL_TOURS = { name: 'approval.channel', add: 'approval.add-channel', remove: 'approval.remove-channel' }
const FORM_TOURS = {
  fieldsView: 'approval-form.fields-view',
  jsonView: 'approval-form.json-view',
  addField: 'approval-form.add-field',
  removeField: 'approval-form.remove-field',
  name: 'approval-form.field-name',
  type: 'approval-form.field-type',
  description: 'approval-form.field-description',
  required: 'approval-form.field-required',
  json: 'approval-form.json',
}

/** Names picked from a list, or typed. */
function NameList({ tours, id, label, names, options, placeholder, onChange, hint }) {
  const { t } = useTranslation('builder')
  const [draft, setDraft] = useState('')
  const listId = `${id}-options`

  const add = () => {
    const next = addName(names, draft)

    if (next !== names) onChange(next)
    setDraft('')
  }

  return (
    <div className="wfb-field">
      <label htmlFor={id}><InfoTip text={hint} />{label}</label>
      {names.length > 0 && (
        <div className="wfb-names">
          {names.map(name => (
            <span key={name} className="wfb-name-chip">
              {name}
              <button type="button" data-tour={tours.remove} onClick={() => onChange(names.filter(n => n !== name))} aria-label={t('fields.remove', { name })} title={t('fields.remove', { name })}>
                <Icon name="close" size={12} />
              </button>
            </span>
          ))}
        </div>
      )}
      <div className="wfb-name-add">
        <input
          data-tour={tours.name}
          data-field-drop="off"
          id={id}
          className="wfb-input"
          list={listId}
          value={draft}
          maxLength={100}
          placeholder={placeholder}
          onChange={e => setDraft(e.target.value)}
          onKeyDown={e => { if (e.key === 'Enter') { e.preventDefault(); add() } }}
        />
        <datalist id={listId}>
          {options.filter(o => !names.includes(o.name)).map(o => <option key={o.name} value={o.name}>{o.note}</option>)}
        </datalist>
        <button type="button" data-tour={tours.add} className="wfb-btn-xs" onClick={add} disabled={!draft.trim()}>
          <Icon name="add" size={13} /> {t('common:actions.add')}
        </button>
      </div>
    </div>
  )
}

/** Who answers an Approval, what they see and fill in, where they are told, and how long it waits. */
export function ApprovalEditor({ step, onChange, context }) {
  const { t } = useTranslation('builder')
  const config = step.config ?? {}
  const [roles, setRoles] = useState([])
  const [channels, setChannels] = useState([])
  // The form is edited as text and stored once it is a JSON object, or removed when it is empty.
  const [schemaText, setSchemaText] = useState(() => formText(config.form))

  useEffect(() => {
    let active = true

    loadRoles().then(list => active && setRoles(list))
    loadChannels().then(list => active && setChannels(list))

    return () => { active = false }
  }, [])

  // Another step selected, or an undo: start from what is stored, unless the text already says it.
  useEffect(() => {
    setSchemaText(current => sameForm(current, config.form) ? current : formText(config.form))
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [step.tempId, JSON.stringify(config.form ?? null)])

  const set = (field, value) => {
    const next = { ...config, [field]: value }

    if (value == null || value === '' || (Array.isArray(value) && value.length === 0) || value === false) delete next[field]

    onChange(next)
  }

  const changeForm = (text) => {
    setSchemaText(text)

    const parsed = formFromText(text)

    if (!parsed.error) set('form', parsed.value)
  }

  const approverRoles = Array.isArray(config.approverRoles) ? config.approverRoles : []
  const channelNames = Array.isArray(config.channels) ? config.channels : []
  const timeout = config.timeoutSeconds
  // Links are only sent on channels: without a role or a channel nobody could ever answer.
  const nobody = approvalNobody(config)

  return (
    <>
      <div className="wfb-field">
        <label><InfoTip text={t('approval.titleHint')} />{t('approval.title')}</label>
        <TemplateInput
          tour="approval.title"
          value={config.title ?? ''}
          onChange={value => set('title', value)}
          context={context}
          placeholder={t('approval.titlePlaceholder', { example: '{{ steps.invoice.result.total }}' })}
          ariaLabel={t('approval.title')}
        />
      </div>

      <div className="wfb-field">
        <label>{t('approval.message')}</label>
        <TemplateInput
          tour="approval.message"
          value={config.message ?? ''}
          onChange={value => set('message', value)}
          context={context}
          placeholder={t('approval.messagePlaceholder', { example: '{{ steps.invoice.result.number }}' })}
          ariaLabel={t('approval.message')}
        />
      </div>

      <NameList
        tours={ROLE_TOURS}
        id={`roles-${step.tempId}`}
        label={t('approval.roles')}
        names={approverRoles}
        options={roles.map(name => ({ name }))}
        placeholder={roles.length ? t('approval.rolesPick') : t('approval.rolesType')}
        onChange={value => set('approverRoles', value)}
        hint={t('approval.rolesHint')}
      />

      <NameList
        tours={CHANNEL_TOURS}
        id={`channels-${step.tempId}`}
        label={t('approval.channels')}
        names={channelNames}
        options={channels.map(c => ({ name: c.name, note: [c.global ? t('approval.channelGlobal') : null, c.enabled ? null : t('approval.channelDisabled')].filter(Boolean).join(', ') }))}
        placeholder={channels.length ? t('approval.channelsPick') : t('approval.channelsType')}
        onChange={value => set('channels', value)}
        hint={t('approval.channelsHint')}
      />

      <div className="wfb-field">
        <label className="wfb-check">
          <input data-tour="approval.allow-links" type="checkbox" checked={config.allowLinkDecision === true} onChange={e => set('allowLinkDecision', e.target.checked)} />
          {t('approval.allowLinks')}
        </label>
        {config.allowLinkDecision === true && (
          <div className="wfb-warning" role="note">
            <Icon name="warning" size={16} />
            <span>{t('approval.allowLinksWarning')}</span>
          </div>
        )}
        {nobody && <span className="wfb-hint wfb-hint--problem">{t('approval.nobody')}</span>}
      </div>

      <div className="wfb-field">
        <InputSchemaEditor
          tours={FORM_TOURS}
          text={schemaText}
          onChange={changeForm}
          title={t('approval.form')}
          hint={t('approval.formHint')}
          emptyNote={t('approval.formEmpty')}
        />
        {formFromText(schemaText).error && <span className="wfb-hint wfb-hint--problem">{t('approval.formInvalid')}</span>}
      </div>

      <div className="wfb-field">
        <label className="wfb-check">
          <input data-tour="approval.time-limit" type="checkbox" checked={timeout != null} onChange={e => set('timeoutSeconds', e.target.checked ? 172800 : null)} />
          {t('timeout.toggle')}
        </label>
        {timeout != null && (
          <input
            data-tour="approval.time-limit-seconds"
            className="wfb-input"
            type="number"
            min={1}
            max={MAX_EVENT_WAIT_SECONDS}
            value={timeout}
            onChange={e => set('timeoutSeconds', e.target.value === '' ? 0 : Number(e.target.value))}
            aria-label={t('timeout.seconds')}
          />
        )}
        <span className="wfb-hint">
          {timeout != null
            ? (timeout > 0 ? t('approval.timeoutSpan', { span: formatSpan(timeout * 1000) }) : t('approval.timeoutPlain'))
            : t('approval.noTimeout')}
        </span>
      </div>

      <span className="wfb-hint">
        <Trans
          t={t}
          i18nKey="approval.result"
          components={{ expression: <code>{`{{ steps.${step.key || 'key'}.result.approved }}`}</code>, comment: <code>comment</code>, form: <code>form</code>, user: <code>userName</code> }}
        />
      </span>
    </>
  )
}

export default ApprovalEditor
