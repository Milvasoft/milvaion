import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import Icon from '../../../components/Icon'
import Select from '../../../components/Select'
import { TemplateInput } from './ExpressionField'
import FileField from '../../../components/JobDataForm/FileField'
import { isFileRef } from '../../../utils/fileRefs'
import {
  DEFAULT_MAX_ROWS, MAX_READ_ROWS, READ_FORMATS, WRITE_FORMATS,
  fileDataExpression, fileDataProblem, fileOperationOf, switchFileOperation,
} from './fileDataNode'

/** Files a read can open, for the file chooser. */
const READABLE = '.csv,.tsv,.txt,.xlsx,.xlsm,.json'

/** Reads a number field: empty is none, text with an expression stays text. */
const numberOrText = (raw) => {
  if (raw === '') return undefined
  if (raw.includes('{{')) return raw

  const number = Number(raw)

  return Number.isFinite(number) ? number : raw
}

/** Shows a value that may be JSON (rows written as a list) as text in a field. */
const asText = (value) => (value == null ? '' : typeof value === 'string' ? value : JSON.stringify(value))

/**
 * The configuration of a file data node: read a CSV, Excel or JSON file into rows, or write rows
 * to a new file. The file, the rows and the names may hold expressions.
 */
function FileDataEditor({ step, onChange, context }) {
  const { t } = useTranslation('fileData')
  const config = step.config ?? {}
  const operation = fileOperationOf(config)
  const format = config.format || (operation === 'read' ? 'auto' : 'csv')
  const set = (changes) => {
    const next = { ...config, ...changes }

    for (const [name, value] of Object.entries(changes)) if (value === undefined) delete next[name]

    onChange(next)
  }
  const found = fileDataProblem(config)

  // Where the file comes from: an upload (a ref), or an expression or content. Empty starts as an upload.
  const fileText = typeof config.file === 'string' ? config.file.trim() : ''
  const [source, setSource] = useState(() => (!fileText || isFileRef(fileText) ? 'upload' : 'expression'))
  const chooseSource = (mode) => {
    setSource(mode)

    // A ref stays when switching to an expression, so it can be edited; anything else does not fit an upload.
    if (mode === 'upload' && fileText && !isFileRef(fileText)) set({ file: '' })
  }
  const showsCsv = format === 'csv' || (operation === 'read' && format === 'auto')
  const showsExcel = format === 'xlsx' || (operation === 'read' && format === 'auto')

  // A write's file name follows its format, so the file opens in the right program.
  const setWriteFormat = (next) => {
    const name = typeof config.fileName === 'string' && !config.fileName.includes('{{') ? config.fileName.replace(/\.(csv|xlsx|json)$/i, '') : null

    set({ format: next, ...(name != null ? { fileName: `${name || 'export'}.${next}` } : {}) })
  }

  return (
    <>
      <div className="wfb-field">
        <label>{t('operation')}</label>
        <Select className="wfb-select" value={operation} onChange={e => onChange(switchFileOperation(config, e.target.value))} aria-label={t('operation')}>
          <option value="read" data-icon="upload_file" data-description={t('operationHints.read')}>{t('operations.read')}</option>
          <option value="write" data-icon="save" data-description={t('operationHints.write')}>{t('operations.write')}</option>
        </Select>
      </div>

      {operation === 'read' ? (
        <>
          <div className="wfb-field">
            <label>{t('file')}</label>
            <div className="jdf-view" role="tablist" aria-label={t('file')}>
              {[['upload', 'upload_file'], ['expression', 'data_object']].map(([mode, icon]) => (
                <button key={mode} type="button" role="tab" aria-selected={source === mode} className={source === mode ? 'is-on' : ''} onClick={() => chooseSource(mode)}>
                  <Icon name={icon} size={16} />{t(`source.${mode}`)}
                </button>
              ))}
            </div>
            {source === 'upload' ? (
              <>
                <FileField value={isFileRef(config.file) ? config.file : undefined} onChange={ref => set({ file: ref ?? '' })} hint={{ accept: READABLE, maxSizeMb: 20 }} retentionDays={0} ariaLabel={t('file')} />
                <span className="wfb-hint">{t('uploadHint')}</span>
              </>
            ) : (
              <>
                <TemplateInput value={config.file ?? ''} onChange={file => set({ file })} context={context} rows={2} placeholder="{{ steps.download.result.ref }}" ariaLabel={t('file')} />
                <span className="wfb-hint">{t('fileHint', { example: '{{ steps.download.result.ref }}' })}</span>
              </>
            )}
          </div>

          <div className="wfb-field">
            <label>{t('format')}</label>
            <Select className="wfb-select" value={format} onChange={e => set({ format: e.target.value })} aria-label={t('format')}>
              {READ_FORMATS.map(f => <option key={f} value={f}>{t(`formats.${f}`)}</option>)}
            </Select>
          </div>

          <label className="wfb-check">
            <input type="checkbox" checked={config.hasHeader !== false} onChange={e => set({ hasHeader: e.target.checked })} />
            <span>{t('hasHeader')}</span>
          </label>

          {showsExcel && (
            <div className="wfb-field">
              <label>{t('sheet')}</label>
              <input className="wfb-input" value={config.sheet ?? ''} placeholder={t('sheetPlaceholder')} aria-label={t('sheet')} onChange={e => set({ sheet: e.target.value || undefined })} />
            </div>
          )}

          {showsCsv && (
            <div className="wfb-field">
              <label>{t('delimiter')}</label>
              <input className="wfb-input" value={config.delimiter ?? ''} placeholder={t('delimiterAuto')} aria-label={t('delimiter')} onChange={e => set({ delimiter: e.target.value || undefined })} />
            </div>
          )}

          <div className="wfb-field">
            <label>{t('skipRows')}</label>
            <input className="wfb-input" value={config.skipRows ?? ''} placeholder="0" aria-label={t('skipRows')} onChange={e => set({ skipRows: numberOrText(e.target.value) })} />
            <span className="wfb-hint">{t('skipRowsHint')}</span>
          </div>

          <div className="wfb-field">
            <label>{t('maxRows')}</label>
            <input className="wfb-input" value={config.maxRows ?? ''} placeholder={String(DEFAULT_MAX_ROWS)} aria-label={t('maxRows')} onChange={e => set({ maxRows: numberOrText(e.target.value) })} />
            <span className="wfb-hint">{t('maxRowsHint', { max: MAX_READ_ROWS })}</span>
          </div>

          <label className="wfb-check">
            <input type="checkbox" checked={config.inferTypes !== false} onChange={e => set({ inferTypes: e.target.checked })} />
            <span>{t('inferTypes')}</span>
          </label>
        </>
      ) : (
        <>
          <div className="wfb-field">
            <label>{t('rows')}</label>
            <TemplateInput value={asText(config.rows)} onChange={rows => set({ rows })} context={context} rows={3} placeholder="{{ steps.load.result.rows }}" ariaLabel={t('rows')} />
            <span className="wfb-hint">{t('rowsHint', { example: '{{ steps.read.result.rows }}' })}</span>
          </div>

          <div className="wfb-field">
            <label>{t('format')}</label>
            <Select className="wfb-select" value={format} onChange={e => setWriteFormat(e.target.value)} aria-label={t('format')}>
              {WRITE_FORMATS.map(f => <option key={f} value={f}>{t(`formats.${f}`)}</option>)}
            </Select>
          </div>

          <div className="wfb-field">
            <label>{t('fileName')}</label>
            <TemplateInput value={config.fileName ?? ''} onChange={fileName => set({ fileName: fileName || undefined })} context={context} placeholder={`export.${format}`} ariaLabel={t('fileName')} />
          </div>

          <div className="wfb-field">
            <label>{t('columns')}</label>
            <input
              className="wfb-input"
              value={Array.isArray(config.columns) ? config.columns.join(', ') : config.columns ?? ''}
              placeholder={t('columnsPlaceholder')}
              aria-label={t('columns')}
              onChange={e => set({ columns: e.target.value.trim() ? e.target.value.split(',').map(c => c.trim()).filter(Boolean) : undefined })}
            />
            <span className="wfb-hint">{t('columnsHint')}</span>
          </div>

          {format === 'xlsx' && (
            <div className="wfb-field">
              <label>{t('sheetName')}</label>
              <input className="wfb-input" value={config.sheet ?? ''} placeholder="Sheet1" aria-label={t('sheetName')} onChange={e => set({ sheet: e.target.value || undefined })} />
            </div>
          )}

          {format === 'csv' && (
            <div className="wfb-field">
              <label>{t('delimiter')}</label>
              <input className="wfb-input" value={config.delimiter ?? ''} placeholder="," aria-label={t('delimiter')} onChange={e => set({ delimiter: e.target.value || undefined })} />
            </div>
          )}
        </>
      )}

      {found && <span className="wfb-hint wfb-hint--problem">{t(`problems.${found.key}`, { ...found.values, name: step.stepName || step.key })}</span>}

      {!found && step.key && (
        <span className="wfb-hint">{t(operation === 'write' ? 'readElsewhereWrite' : 'readElsewhereRead', { expression: fileDataExpression(step.key, operation) })}</span>
      )}
    </>
  )
}

export default FileDataEditor
