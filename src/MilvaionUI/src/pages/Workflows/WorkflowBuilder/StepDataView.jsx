import { useMemo } from 'react'
import Icon from '../../../components/Icon'
import JsonView from '../../../components/JsonView'
import { parseResult } from './useSampleRun'
import { ALL, startFieldDrag } from './expressions'

const MAX_FIELDS = 200
const MAX_ROWS = 50
const MAX_COLUMNS = 30

const stepStatusLabels = { 0: 'Pending', 1: 'Running', 2: 'Completed', 3: 'Failed', 4: 'Skipped', 5: 'Cancelled', 6: 'Delayed' }

const typeOf = (value) => value === null ? 'null' : Array.isArray(value) ? 'array' : typeof value

const isObject = (value) => value !== null && typeof value === 'object' && !Array.isArray(value)

/** The fields of a sample value. Used when the worker did not describe its result. */
function fieldsOf(value, path = []) {
  if (!isObject(value) || path.length > 4) return []

  return Object.entries(value).flatMap(([key, child]) => [
    { path: [...path, key], type: typeOf(child) },
    ...fieldsOf(child, [...path, key]),
  ])
}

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

function SchemaRows({ stepKey, fields, fromSample }) {
  return (
    <div className="wfb-data-schema">
      <Field stepKey={stepKey} path={[]}>
        <Icon name="data_object" size={12} /> entire result
      </Field>

      {fields.slice(0, MAX_FIELDS).map(field => (
        <Field key={field.path.join('\u001f')} stepKey={stepKey} path={field.path} title={field.description || undefined}>
          <span style={{ paddingLeft: `${(field.path.length - 1) * 12}px` }}>{field.path[field.path.length - 1]}</span>
          <em className={`wfb-schema-field-type wfb-schema-type--${field.type}`}>{field.format || field.type}</em>
        </Field>
      ))}

      {fields.length > MAX_FIELDS && <span className="wfb-data-note">{fields.length - MAX_FIELDS} more fields are not listed.</span>}
      {fields.length === 0 && <span className="wfb-data-note">The worker did not describe this result.</span>}
      {fromSample && fields.length > 0 && (
        <span className="wfb-data-note">Not described by the worker. These are the fields of the sample.</span>
      )}
    </div>
  )
}

function ArrayTable({ stepKey, value }) {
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
                  <Field stepKey={stepKey} path={[ALL, column]} title={`${column} of every item`}>{column}</Field>
                </th>
              ))
              : <th><Field stepKey={stepKey} path={[ALL]} title="Every item">value</Field></th>}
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
      {value.length > MAX_ROWS && <span className="wfb-data-note">First {MAX_ROWS} of {value.length} items.</span>}
    </div>
  )
}

function ObjectTable({ stepKey, value }) {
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
      {entries.length > MAX_FIELDS && <span className="wfb-data-note">First {MAX_FIELDS} of {entries.length} fields.</span>}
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
function StepDataView({ stepKey, resultFields = [], stepRun, sampleState, view }) {
  const result = useMemo(() => parseResult(stepRun?.outputData), [stepRun?.outputData])

  if (view === 'schema') {
    const described = resultFields.map(field => ({ ...field, path: field.name.split('.') }))
    const fields = described.length > 0 ? described : fieldsOf(result.value)

    return <SchemaRows stepKey={stepKey} fields={fields} fromSample={described.length === 0} />
  }

  if (!result.present) {
    const reason = sampleState === 'loading' ? 'Loading the last run…'
      : sampleState === 'error' ? 'The last run could not be loaded.'
        : sampleState !== 'ready' ? 'No sample data: this workflow has no finished run yet.'
          : !stepRun ? 'No sample data: this step was not part of the last run.'
            : `No sample data: this step returned nothing in the last run (${stepStatusLabels[stepRun.status] ?? 'unknown status'}).`

    return <span className="wfb-data-note">{reason}</span>
  }

  if (view === 'json') return <JsonView data={stepRun.outputData} name="result" maxHeight={300} />

  if (Array.isArray(result.value)) return <ArrayTable stepKey={stepKey} value={result.value} />
  if (isObject(result.value)) return <ObjectTable stepKey={stepKey} value={result.value} />

  return <Field stepKey={stepKey} path={[]}>{cellText(result.value)}</Field>
}

export default StepDataView
