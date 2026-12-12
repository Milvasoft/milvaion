import { useEffect, useId, useMemo, useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../../Icon'
import InfoTip from '../../InfoTip'
import SecretPicker from '../../SecretPicker'
import secretService from '../../../services/secretService'
import { normalizeEditorHint } from '../../../utils/editorHints'
import { getAt, schemaAt, setAt } from '../jobDataModel'
import { ChoiceSelect, CodeField, Field, FieldGrid, KeyValueEditor, NumberInput, Section, Segmented, Switch, TextInput } from '../fields'
import { EnumOrText, Note, OtherSettings, PlaceholderBar } from './workerFormParts'
import { enumOf, matchOption, sqlPlaceholders } from './workerFormUtils'

const COMMAND_TYPES = ['Text', 'StoredProcedure']
const QUERY_TYPES = ['NonQuery', 'Scalar', 'Reader']
const ISOLATION_LEVELS = ['ReadUncommitted', 'ReadCommitted', 'RepeatableRead', 'Serializable', 'Snapshot']
const QUERY_ICONS = { NonQuery: 'edit_note', Scalar: 'looks_one', Reader: 'table_rows' }

const PROVIDERS = ['PostgreSql', 'SqlServer', 'MySql']
const SECRET_REFERENCE = /^\{\{\s*secret:([^}]+?)\s*\}\}$/

const DRAWN = ['connectionName', 'connectionString', 'provider', 'query', 'parameters', 'commandType', 'queryType', 'timeoutSeconds', 'useTransaction', 'isolationLevel', 'maxRows']

/**
 * Job data form of the SQL worker: connection, what kind of command it is and what it returns, the SQL itself, parameters
 * matched against the @name / :name placeholders of the query, and the execution options.
 */
function SqlQueryForm({ schema, data, onChange, disabled = false }) {
  const { t } = useTranslation('workerForms')
  const ids = { connection: useId(), secret: useId(), query: useId(), timeout: useId(), maxRows: useId(), isolation: useId() }

  const set = (name, value) => onChange(setAt(data, name, value))

  // Where the connection comes from: one of the worker's own, or a connection string kept in a project secret.
  const connectionString = getAt(data, 'connectionString')
  const [source, setSource] = useState(() => (connectionString && !getAt(data, 'connectionName') ? 'secret' : 'worker'))
  const [secretNames, setSecretNames] = useState([])

  useEffect(() => {
    if (source !== 'secret') return undefined
    let alive = true

    secretService.getAll()
      .then(r => { if (alive) setSecretNames((r?.data?.data || r?.data || []).map(s => s.name)) })
      .catch(() => { if (alive) setSecretNames(null) })

    return () => { alive = false }
  }, [source])

  const pickSource = (next) => {
    setSource(next)
    // The other way's fields go, so the worker never sees both.
    onChange(next === 'secret'
      ? setAt(data, 'connectionName', undefined)
      : setAt(setAt(data, 'connectionString', undefined), 'provider', undefined))
  }

  const secretName = typeof connectionString === 'string' ? (connectionString.match(SECRET_REFERENCE)?.[1] ?? connectionString) : ''
  const optionsOf = (name, fallback) => {
    const list = enumOf(schema, name)
    return list.length > 0 ? list : fallback
  }

  const commandTypes = optionsOf('commandType', COMMAND_TYPES)
  const queryTypes = optionsOf('queryType', QUERY_TYPES)
  const isolationLevels = optionsOf('isolationLevel', ISOLATION_LEVELS)
  const providers = optionsOf('provider', PROVIDERS)

  const commandType = matchOption(getAt(data, 'commandType'), commandTypes, schemaAt(schema, 'commandType')?.default ?? 'Text')
  const queryType = matchOption(getAt(data, 'queryType'), queryTypes, schemaAt(schema, 'queryType')?.default ?? 'NonQuery')
  const isProcedure = String(commandType).toLowerCase() === 'storedprocedure'

  const query = getAt(data, 'query')
  const queryText = typeof query === 'string' ? query : undefined
  const parameters = getAt(data, 'parameters')
  const paramObject = parameters && typeof parameters === 'object' && !Array.isArray(parameters) ? parameters : undefined
  const used = useMemo(() => (isProcedure ? [] : sqlPlaceholders(queryText)), [isProcedure, queryText])

  const useTransaction = getAt(data, 'useTransaction') === true
  const editor = normalizeEditorHint(schemaAt(schema, 'query')?.['x-milvaion-editor'])
  const connections = enumOf(schema, 'connectionName')

  const timeout = getAt(data, 'timeoutSeconds')
  const maxRows = getAt(data, 'maxRows')
  const optionsSet = (typeof timeout === 'number' && timeout > 0) || (typeof maxRows === 'number' && maxRows > 0) || useTransaction
  const paramCount = paramObject ? Object.keys(paramObject).length : 0

  const label = (group, value) => t(`sql.${group}.${value}`, { defaultValue: value })

  return (
    <div className="sqlf">
      <Field label={<><InfoTip text={t('sql.sourceHint')} />{t('sql.source')}</>}>
        <Segmented
          value={source}
          onChange={pickSource}
          options={[{ value: 'worker', label: t('sql.sourceWorker'), icon: 'dns' }, { value: 'secret', label: t('sql.sourceSecret'), icon: 'key' }]}
          disabled={disabled}
          ariaLabel={t('sql.source')}
        />
      </Field>

      {source === 'secret' && (
        <div className="sqlf-top">
          <Field label={<><InfoTip text={t('sql.secretHint')} />{t('sql.secret')}</>} required htmlFor={ids.secret}>
            <SecretPicker
              id={ids.secret}
              value={secretName}
              onChange={(name) => set('connectionString', name ? `{{secret:${name}}}` : undefined)}
              names={secretNames}
              onNamesChange={setSecretNames}
              emptyLabel={t('sql.pickSecret')}
              suggestedName="database-connection"
              placeholder="orders-db"
            />
          </Field>
          <Field label={t('sql.provider')} required>
            <Segmented
              value={matchOption(getAt(data, 'provider'), providers, '')}
              onChange={(v) => set('provider', v)}
              options={providers.map(v => ({ value: v, label: label('providers', v) }))}
              disabled={disabled}
              ariaLabel={t('sql.provider')}
            />
          </Field>
        </div>
      )}

      <div className="sqlf-top">
        {source === 'worker' && (
        <Field label={t('sql.connection')} required htmlFor={ids.connection} hint={connections.length === 0 ? t('sql.connectionFreeHint') : undefined}>
          <EnumOrText
            id={ids.connection}
            options={connections}
            value={getAt(data, 'connectionName')}
            onChange={(v) => set('connectionName', v)}
            placeholder={connections.length > 0 ? t('sql.pickConnection') : t('sql.connectionPlaceholder')}
            disabled={disabled}
            ariaLabel={t('sql.connection')}
          />
        </Field>
        )}
        <Field label={t('sql.commandType')}>
          <Segmented
            value={commandType}
            onChange={(v) => set('commandType', v)}
            options={commandTypes.map(v => ({ value: v, label: label('commandTypes', v), icon: v === 'StoredProcedure' ? 'functions' : 'code' }))}
            disabled={disabled}
            ariaLabel={t('sql.commandType')}
          />
        </Field>
      </div>

      <div className="sqlf-returns">
        <div className="sqlf-returns-head">
          <span className="jdf-label">{t('sql.queryType')}</span>
          <Segmented
            value={queryType}
            onChange={(v) => set('queryType', v)}
            options={queryTypes.map(v => ({ value: v, label: label('queryTypes', v), icon: QUERY_ICONS[v] }))}
            disabled={disabled}
            ariaLabel={t('sql.queryType')}
          />
        </div>
        <p className="sqlf-returns-text">
          <Icon name="subdirectory_arrow_right" size={15} />
          {t(`sql.returns.${queryType}`, { defaultValue: '' }) || t('sql.returns.unknown')}
        </p>
      </div>

      {isProcedure && !(queryText ?? '').includes('\n') ? (
        <Field label={t('sql.procedureName')} required htmlFor={ids.query} hint={t('sql.procedureHint')}>
          <TextInput id={ids.query} value={queryText} onChange={(v) => set('query', v)} placeholder="dbo.usp_RefreshTotals" disabled={disabled} mono />
        </Field>
      ) : (
        <Field
          label={isProcedure ? t('sql.procedureName') : t('sql.query')}
          required
          htmlFor={ids.query}
          aside={<span className="jdf-kind">{editor?.dialect ? `SQL · ${editor.dialect}` : 'SQL'}</span>}
          hint={isProcedure ? t('sql.procedureHint') : t('sql.queryHint')}
        >
          <CodeField id={ids.query} value={queryText} onChange={(v) => set('query', v)} kind="sql" dialect={editor?.dialect ?? ''} disabled={disabled} ariaLabel={t('sql.query')} minHeight={220} />
        </Field>
      )}

      <Section
        title={t('sql.parameters')}
        icon="data_object"
        defaultOpen={paramCount > 0 || used.length > 0}
        hint={t('sql.parametersHint')}
        badge={paramCount > 0 ? <span className="jdf-tab-count">{paramCount}</span> : null}
      >
        <p className="jdf-section-desc">{isProcedure ? t('sql.parametersProcedureDesc') : t('sql.parametersDesc')}</p>
        <PlaceholderBar
          used={used}
          values={paramObject}
          onChange={(v) => set('parameters', v)}
          format={(name) => `@${name}`}
          disabled={disabled}
          sourceLabel={t('sql.inQuery')}
        />
        <KeyValueEditor
          value={paramObject}
          onChange={(v) => set('parameters', v)}
          keyPlaceholder={t('sql.paramName')}
          valuePlaceholder={t('sql.paramValue')}
          valueType="any"
          suggestions={used}
          disabled={disabled}
        />
        <small className="jdf-hint">{t('sql.paramTyping')}</small>
      </Section>

      <Section title={t('sql.options')} icon="tune" defaultOpen={optionsSet} hint={t('sql.optionsHint')}>
        <FieldGrid>
          <Field label={t('sql.timeout')} htmlFor={ids.timeout} hint={t('sql.timeoutHint')}>
            <NumberInput id={ids.timeout} value={typeof timeout === 'number' ? timeout : undefined} onChange={(v) => set('timeoutSeconds', v)} integer min={0} placeholder={t('sql.timeoutPlaceholder')} suffix="s" disabled={disabled} />
          </Field>
          <Field label={t('sql.maxRows')} htmlFor={ids.maxRows} hint={queryType === 'Reader' ? t('sql.maxRowsHint') : t('sql.maxRowsReaderOnly')}>
            <NumberInput id={ids.maxRows} value={typeof maxRows === 'number' ? maxRows : undefined} onChange={(v) => set('maxRows', v)} integer min={0} placeholder={t('sql.unlimited')} disabled={disabled || (queryType !== 'Reader' && !(maxRows > 0))} />
          </Field>
        </FieldGrid>
        <div className={`sqlf-tx${useTransaction ? ' is-on' : ''}`}>
          <Switch checked={useTransaction} onChange={(v) => set('useTransaction', v ? true : undefined)} label={t('sql.useTransaction')} hint={t('sql.useTransactionHint')} disabled={disabled} />
          {useTransaction && (
            <Field label={t('sql.isolation')} htmlFor={ids.isolation} hint={t(`sql.isolationHints.${matchOption(getAt(data, 'isolationLevel'), isolationLevels, 'ReadCommitted')}`, { defaultValue: '' }) || undefined}>
              <ChoiceSelect
                id={ids.isolation}
                value={getAt(data, 'isolationLevel')}
                onChange={(v) => set('isolationLevel', v)}
                options={isolationLevels.map(v => ({ value: v, label: label('isolationLevels', v) }))}
                placeholder={t('sql.defaultIsolation', { value: label('isolationLevels', schemaAt(schema, 'isolationLevel')?.default ?? 'ReadCommitted') })}
                disabled={disabled}
                ariaLabel={t('sql.isolation')}
              />
            </Field>
          )}
        </div>
        <Note>{t('sql.readOnlyNote')}</Note>
      </Section>

      <OtherSettings schema={schema} data={data} onChange={onChange} disabled={disabled} drawn={DRAWN} />
    </div>
  )
}

SqlQueryForm.propTypes = {
  schema: PropTypes.object.isRequired,
  data: PropTypes.object.isRequired,
  onChange: PropTypes.func.isRequired,
  disabled: PropTypes.bool,
}

export default SqlQueryForm
