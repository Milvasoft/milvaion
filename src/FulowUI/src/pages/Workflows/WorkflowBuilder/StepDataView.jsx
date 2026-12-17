import { useMemo } from 'react'
import { useTranslation } from 'react-i18next'
import Icon from '../../../components/Icon'
import JsonView from '../../../components/JsonView'
import { parseResult } from './useSampleRun'
import { ALL, startFieldDrag } from './expressions'
import { stepFields } from './stepFields'

const MAX_FIELDS = 200
const MAX_ROWS = 50
const MAX_COLUMNS = 30

// Keys of data.stepStatus, by WorkflowStepStatus.
const stepStatusKeys = { 0: 'pending', 1: 'running', 2: 'completed', 3: 'failed', 4: 'skipped', 5: 'cancelled', 6: 'delayed' }

const isObject = (value) => value !== null && typeof value === 'object' && !Array.isArray(value)

function cellText(value) {
  const text = typeof value === 'string' ? value : JSON.stringify(value)

  if (text === undefined) return ''

  return text.length > 80 ? `${text.slice(0, 80)}…` : text
}

/** A field that can be dragged into a parameter. Without `stepKey` it is only shown. */
function Field({ stepKey, path, title, children }) {
  return (
    <span
      className={`wfb-data-field${stepKey ? ' is-draggable' : ''}`}
      draggable={!!stepKey}
      onDragStart={stepKey ? e => startFieldDrag(e, { key: stepKey, path }) : undefined}
      title={title}
    >
      {children}
    </span>
  )
}

function SchemaRows({ stepKey, fields, fromSample, engine }) {
  const { t } = useTranslation('builder')
  return (
    <div className="wfb-data-schema">
      <Field stepKey={stepKey} path={[]}>
        <Icon name="data_object" size={12} /> {t('data.entireResult')}
      </Field>

      {fields.slice(0, MAX_FIELDS).map(field => (
        <Field key={field.path.join('\u001f')} stepKey={stepKey} path={field.path} title={field.description || undefined}>
          <span style={{ paddingLeft: `${(field.path.length - 1) * 12}px` }}>{field.path[field.path.length - 1]}</span>
          <em className={`wfb-schema-field-type wfb-schema-type--${field.type}`}>{field.format || field.type}</em>
        </Field>
      ))}

      {fields.length > MAX_FIELDS && <span className="wfb-data-note">{t('data.moreFields', { count: fields.length - MAX_FIELDS })}</span>}
      {fields.length === 0 && <span className="wfb-data-note">{t('data.notDescribed')}</span>}
      {fromSample && !engine && fields.length > 0 && (
        <span className="wfb-data-note">{t('data.fromSample')}</span>
      )}
    </div>
  )
}

function ArrayTable({ stepKey, value }) {
  const { t } = useTranslation('builder')
  const rows = value.slice(0, MAX_ROWS)
  const columns = rows.length > 0 && rows.every(isObject)
    ? [...new Set(rows.flatMap(row => Object.keys(row)))].slice(0, MAX_COLUMNS)
    : null

  return (
    <div className="wfb-data-table-wrap">
      <table className="wfb-data-table">
        <thead>
          <tr>
            <th>#</th>
            {columns
              ? columns.map(column => (
                <th key={column}>
                  <Field stepKey={stepKey} path={[ALL, column]} title={t('data.columnOfEvery', { column })}>{column}</Field>
                </th>
              ))
              : <th><Field stepKey={stepKey} path={[ALL]} title={t('data.everyItem')}>{t('data.value')}</Field></th>}
          </tr>
        </thead>
        <tbody>
          {rows.map((row, index) => (
            <tr key={index}>
              <td>{index}</td>
              {columns
                ? columns.map(column => (
                  <td key={column}><Field stepKey={stepKey} path={[index, column]}>{cellText(row[column])}</Field></td>
                ))
                : <td><Field stepKey={stepKey} path={[index]}>{cellText(row)}</Field></td>}
            </tr>
          ))}
        </tbody>
      </table>
      {value.length > MAX_ROWS && <span className="wfb-data-note">{t('data.firstItems', { first: MAX_ROWS, count: value.length })}</span>}
    </div>
  )
}

function ObjectTable({ stepKey, value }) {
  const { t } = useTranslation('builder')
  const entries = Object.entries(value)

  return (
    <div className="wfb-data-table-wrap">
      <table className="wfb-data-table">
        <tbody>
          {entries.slice(0, MAX_FIELDS).map(([key, child]) => (
            <tr key={key}>
              <th><Field stepKey={stepKey} path={[key]}>{key}</Field></th>
              <td>{cellText(child)}</td>
            </tr>
          ))}
        </tbody>
      </table>
      {entries.length > MAX_FIELDS && <span className="wfb-data-note">{t('data.firstFields', { first: MAX_FIELDS, count: entries.length })}</span>}
    </div>
  )
}

/**
 * What one step returned, as its schema, a table or JSON. Values are always those of the last
 * run; without one the table and JSON views say so instead of showing an example.
 *
 * @param {string|null} stepKey Key of the step the fields are dragged from, or null to only show them.
 * @param {object[]} resultFields Result schema from the worker, flattened.
 * @param {object|undefined} stepRun The step in the sample run.
 * @param {string} sampleState State of `useSampleRun`.
 * @param {'schema'|'table'|'json'} view
 */
function StepDataView({ stepKey, resultFields = [], stepRun, sampleState, view, engine = false }) {
  const { t } = useTranslation('builder')
  const result = useMemo(() => parseResult(stepRun?.outputData), [stepRun?.outputData])

  if (view === 'schema') {
    // A step the engine runs has no worker to describe its result: its fields are those of its last run.
    return <SchemaRows stepKey={stepKey} engine={engine} {...stepFields(resultFields, result.value)} />
  }

  if (!result.present) {
    const status = stepStatusKeys[stepRun?.status] ? t(`data.stepStatus.${stepStatusKeys[stepRun.status]}`) : t('data.unknownStatus')
    const reason = sampleState === 'loading' ? t('data.loadingRun')
      : sampleState === 'error' ? t('data.runFailed')
        : sampleState !== 'ready' ? t('data.noRun')
          : !stepRun ? t('data.notInRun')
            : t('data.returnedNothing', { status })

    return <span className="wfb-data-note">{reason}</span>
  }

  if (view === 'json') return <JsonView data={stepRun.outputData} name="result" maxHeight={300} />

  if (Array.isArray(result.value)) return <ArrayTable stepKey={stepKey} value={result.value} />
  if (isObject(result.value)) return <ObjectTable stepKey={stepKey} value={result.value} />

  return <Field stepKey={stepKey} path={[]}>{cellText(result.value)}</Field>
}

export default StepDataView
