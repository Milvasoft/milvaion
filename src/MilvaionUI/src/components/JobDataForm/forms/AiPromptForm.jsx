import { useId, useMemo, useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../../Icon'
import { getAt, schemaAt, setAt } from '../jobDataModel'
import { CodeField, Field, FieldGrid, KeyValueEditor, NumberInput, Section, Segmented, SuggestInput, TextInput } from '../fields'
import { EnumOrText, Note, OtherSettings, PlaceholderBar } from './workerFormParts'
import { enumOf, isSecretReference, matchOption, promptPlaceholders } from './workerFormUtils'

const DRAWN = ['connection', 'configName', 'model', 'systemPrompt', 'prompt', 'variables', 'responseFormat', 'maxTokens', 'temperature', 'effort', 'apiKey']
const FORMATS = ['Text', 'Json']
const EFFORTS = ['low', 'medium', 'high', 'xhigh', 'max']

/**
 * Job data form of the AI worker: which connection and model answer, the system prompt and prompt with their {{variables}}
 * matched to values, and how the answer comes back.
 */
function AiPromptForm({ schema, data, onChange, disabled = false }) {
  const { t } = useTranslation('workerForms')
  const ids = { connection: useId(), config: useId(), model: useId(), system: useId(), prompt: useId(), maxTokens: useId(), temperature: useId(), apiKey: useId() }
  const [showKey, setShowKey] = useState(false)

  const set = (name, value) => onChange(setAt(data, name, value))
  const str = (name) => {
    const v = getAt(data, name)
    return typeof v === 'string' ? v : undefined
  }

  const configs = enumOf(schema, 'configName')
  const models = enumOf(schema, 'model')
  const connectionOptions = enumOf(schema, 'connection')
  const enumFormats = enumOf(schema, 'responseFormat')
  const formats = enumFormats.length > 0 ? enumFormats : FORMATS
  const format = matchOption(getAt(data, 'responseFormat'), formats, schemaAt(schema, 'responseFormat')?.default ?? 'Text')

  const systemPrompt = str('systemPrompt')
  const prompt = str('prompt')
  const variables = getAt(data, 'variables')
  const varObject = variables && typeof variables === 'object' && !Array.isArray(variables) ? variables : undefined
  const used = useMemo(() => promptPlaceholders(systemPrompt, prompt), [systemPrompt, prompt])
  const varCount = varObject ? Object.keys(varObject).length : 0

  const maxTokens = getAt(data, 'maxTokens')
  const temperature = getAt(data, 'temperature')
  const effortRaw = str('effort')
  const effort = effortRaw ? effortRaw.toLowerCase() : ''
  const apiKey = str('apiKey')
  const plainKey = !!apiKey && !isSecretReference(apiKey) && !apiKey.includes('{{')
  const maxTokensDefault = schemaAt(schema, 'maxTokens')?.default ?? 4096
  const outputSet = getAt(data, 'responseFormat') !== undefined || typeof maxTokens === 'number' || typeof temperature === 'number' || !!effort

  const connection = str('connection')
  const sourceSummary = [connection, str('configName'), str('model')].filter(Boolean).join(' · ')

  return (
    <div className="aif">
      <div className="aif-source">
        <div className="aif-source-head">
          <Icon name="hub" size={18} />
          <span className="aif-source-title">{t('ai.source')}</span>
          {sourceSummary && <span className="aif-source-summary">{sourceSummary}</span>}
        </div>
        <FieldGrid columns={3}>
          <Field label={t('ai.connection')} htmlFor={ids.connection} hint={t('ai.connectionHint')}>
            <EnumOrText id={ids.connection} options={connectionOptions} value={connection} onChange={(v) => set('connection', v)} placeholder={t('ai.connectionPlaceholder')} disabled={disabled} ariaLabel={t('ai.connection')} />
          </Field>
          <Field label={t('ai.config')} htmlFor={ids.config} hint={connection ? t('ai.configOverridden') : t('ai.configHint')}>
            <EnumOrText id={ids.config} options={configs} value={getAt(data, 'configName')} onChange={(v) => set('configName', v)} placeholder={t('ai.defaultConfig')} disabled={disabled} ariaLabel={t('ai.config')} />
          </Field>
          <Field label={t('ai.model')} htmlFor={ids.model} hint={t('ai.modelHint')}>
            <SuggestInput id={ids.model} value={str('model') ?? ''} onChange={(v) => set('model', v || undefined)} suggestions={models} placeholder={models[0] ?? t('ai.defaultModel')} disabled={disabled} ariaLabel={t('ai.model')} />
          </Field>
        </FieldGrid>
      </div>

      <Section title={t('ai.systemPrompt')} icon="psychology" defaultOpen={!!systemPrompt} hint={t('ai.systemPromptHint')} badge={systemPrompt ? <span className="jdf-set-dot" /> : null}>
        <CodeField id={ids.system} value={systemPrompt} onChange={(v) => set('systemPrompt', v)} kind="markdown" disabled={disabled} ariaLabel={t('ai.systemPrompt')} minHeight={110} />
      </Section>

      <Field label={t('ai.prompt')} required htmlFor={ids.prompt} hint={t('ai.promptHint', { example: '{{name}}' })} aside={<span className="jdf-kind">Markdown</span>}>
        <CodeField id={ids.prompt} value={prompt} onChange={(v) => set('prompt', v)} kind="markdown" disabled={disabled} ariaLabel={t('ai.prompt')} minHeight={200} />
      </Field>

      <Section
        title={t('ai.variables')}
        icon="data_object"
        defaultOpen={varCount > 0 || used.length > 0}
        hint={t('ai.variablesHint')}
        badge={varCount > 0 ? <span className="jdf-tab-count">{varCount}</span> : null}
      >
        <p className="jdf-section-desc">{t('ai.variablesDesc')}</p>
        <PlaceholderBar
          used={used}
          values={varObject}
          onChange={(v) => set('variables', v)}
          format={(name) => `{{${name}}}`}
          disabled={disabled}
          sourceLabel={t('ai.inPrompts')}
        />
        <KeyValueEditor
          value={varObject}
          onChange={(v) => set('variables', v)}
          keyPlaceholder={t('ai.varName')}
          valuePlaceholder={t('ai.varValue')}
          valueType="any"
          suggestions={used}
          disabled={disabled}
        />
      </Section>

      <Section title={t('ai.output')} icon="output" defaultOpen={outputSet} hint={t('ai.outputHint')}>
        <Field label={t('ai.responseFormat')} hint={t(`ai.formatHints.${format}`, { defaultValue: '' }) || undefined}>
          <Segmented
            value={format}
            onChange={(v) => set('responseFormat', v)}
            options={formats.map(f => ({ value: f, label: t(`ai.formats.${f}`, { defaultValue: f }), icon: f === 'Json' ? 'data_object' : 'notes' }))}
            disabled={disabled}
            ariaLabel={t('ai.responseFormat')}
          />
        </Field>
        <FieldGrid>
          <Field label={t('ai.maxTokens')} htmlFor={ids.maxTokens} hint={t('ai.maxTokensHint')}>
            <NumberInput id={ids.maxTokens} value={typeof maxTokens === 'number' ? maxTokens : undefined} onChange={(v) => set('maxTokens', v)} integer min={1} max={128000} placeholder={String(maxTokensDefault)} disabled={disabled} />
            {typeof maxTokens === 'number' && (maxTokens < 1 || maxTokens > 128000) && <small className="jdf-error">{t('ai.maxTokensRange')}</small>}
          </Field>
          <Field label={t('ai.temperature')} htmlFor={ids.temperature} hint={t('ai.temperatureHint')}>
            <NumberInput id={ids.temperature} value={typeof temperature === 'number' ? temperature : undefined} onChange={(v) => set('temperature', v)} min={0} max={2} step={0.1} placeholder={t('ai.providerDefault')} disabled={disabled} />
          </Field>
        </FieldGrid>
        <Field label={t('ai.effort')} hint={t('ai.effortHint')}>
          <Segmented
            size="sm"
            value={EFFORTS.includes(effort) ? effort : effort ? effortRaw : ''}
            onChange={(v) => set('effort', v || undefined)}
            options={[
              { value: '', label: t('ai.effortDefault') },
              ...EFFORTS.map(e => ({ value: e, label: t(`ai.efforts.${e}`), title: e === 'xhigh' || e === 'max' ? t('ai.claudeOnly') : undefined })),
              ...(effort && !EFFORTS.includes(effort) ? [{ value: effortRaw, label: effortRaw }] : []),
            ]}
            disabled={disabled}
            ariaLabel={t('ai.effort')}
          />
        </Field>
      </Section>

      <Section title={t('ai.credentials')} icon="key" defaultOpen={!!apiKey} hint={t('ai.credentialsHint')} badge={apiKey ? <span className="jdf-set-dot" /> : null}>
        <Field
          label={t('ai.apiKey')}
          htmlFor={ids.apiKey}
          hint={t('ai.apiKeyHint', { example: '{{secret:my-ai-key}}' })}
          aside={apiKey ? (
            <button type="button" className="wkf-link" onClick={() => setShowKey(v => !v)}>
              <Icon name={showKey ? 'visibility_off' : 'visibility'} size={15} />{showKey ? t('ai.hide') : t('ai.show')}
            </button>
          ) : null}
        >
          <TextInput id={ids.apiKey} type={showKey ? 'text' : 'password'} value={apiKey} onChange={(v) => set('apiKey', v)} placeholder="{{secret:my-ai-key}}" disabled={disabled} mono autoComplete="new-password" />
        </Field>
        {plainKey && <Note tone="warning">{t('ai.plainKeyWarning')}</Note>}
      </Section>

      <OtherSettings schema={schema} data={data} onChange={onChange} disabled={disabled} drawn={DRAWN} />
    </div>
  )
}

AiPromptForm.propTypes = {
  schema: PropTypes.object.isRequired,
  data: PropTypes.object.isRequired,
  onChange: PropTypes.func.isRequired,
  disabled: PropTypes.bool,
}

export default AiPromptForm
