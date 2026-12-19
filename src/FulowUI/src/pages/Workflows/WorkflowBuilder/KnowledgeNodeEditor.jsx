import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import Icon from '../../../components/Icon'
import InfoTip from '../../../components/InfoTip'
import Select from '../../../components/Select'
import FileField from '../../../components/JobDataForm/FileField'
import { isFileRef } from '../../../utils/fileRefs'
import { TemplateInput } from './ExpressionField'
import KnowledgeBasePicker from './KnowledgeBasePicker'
import {
  DEFAULT_TOP_K, KNOWLEDGE_FILE_ACCEPT, KNOWLEDGE_FILE_MAX_MB, KNOWLEDGE_OPERATIONS, MAX_TOP_K,
  knowledgeExpression, knowledgeOperationOf, knowledgeProblem, knowledgeSourceOf, switchKnowledgeOperation, switchKnowledgeSource,
} from './knowledgeNode'

/** Reads a number field: empty is none, text with an expression stays text. */
const numberOrText = (raw) => {
  if (raw === '') return undefined
  if (raw.includes('{{')) return raw

  const number = Number(raw)

  return Number.isFinite(number) ? number : raw
}

const SOURCES = [
  ['text', 'notes', 'knowledge-step.from-text'],
  ['upload', 'upload_file', 'knowledge-step.upload'],
  ['expression', 'data_object', 'knowledge-step.from-step'],
]

/**
 * The configuration of a knowledge node: add a document to a base, search a base by meaning, or
 * delete a document. Names, text, the file and the query may hold expressions.
 */
function KnowledgeNodeEditor({ step, onChange, context }) {
  const { t } = useTranslation('knowledge')
  const config = step.config ?? {}
  const operation = knowledgeOperationOf(config)
  const set = (changes) => {
    const next = { ...config, ...changes }

    for (const [name, value] of Object.entries(changes)) if (value === undefined) delete next[name]

    onChange(next)
  }
  const found = knowledgeProblem(config)

  // Where an added document's content comes from. Kept here, as an empty file fits two of them.
  const [source, setSource] = useState(() => knowledgeSourceOf(config))
  const chooseSource = (mode) => {
    const fileText = typeof config.file === 'string' ? config.file.trim() : ''

    setSource(mode)

    // A ref stays when switching between an upload and an expression, so it can be edited.
    if (mode === 'text') onChange(switchKnowledgeSource(config, 'text'))
    else if (source === 'text') onChange(switchKnowledgeSource(config, 'file'))
    else if (mode === 'upload' && fileText && !isFileRef(fileText)) set({ file: '' })
  }

  return (
    <>
      <div className="wfb-field">
        <label>{t('node.operation')}</label>
        <Select data-tour="knowledge-step.operation" className="wfb-select" value={operation} onChange={e => { setSource('text'); onChange(switchKnowledgeOperation(config, e.target.value)) }} aria-label={t('node.operation')}>
          {KNOWLEDGE_OPERATIONS.map(op => (
            <option key={op} value={op} data-icon={{ add: 'note_add', search: 'search', delete: 'delete' }[op]} data-description={t(`node.operationHints.${op}`)}>{t(`node.operations.${op}`)}</option>
          ))}
        </Select>
      </div>

      <div className="wfb-field">
        <label htmlFor={`kb-base-${step.tempId}`}><InfoTip text={t('node.knowledgeBaseHint')} />{t('picker.label')}</label>
        <KnowledgeBasePicker tour="knowledge-step.base" id={`kb-base-${step.tempId}`} value={config.knowledgeBase} onChange={knowledgeBase => set({ knowledgeBase })} />
      </div>

      {operation === 'search' && (
        <>
          <div className="wfb-field">
            <label><InfoTip text={t('node.queryHint')} />{t('node.query')}</label>
            <TemplateInput tour="knowledge-step.query" value={config.query ?? ''} onChange={query => set({ query })} context={context} rows={2} placeholder="{{ input.question }}" ariaLabel={t('node.query')} />
          </div>

          <div className="wfb-field">
            <label><InfoTip text={t('node.topKHint', { max: MAX_TOP_K })} />{t('node.topK')}</label>
            <input data-tour="knowledge-step.top-k" className="wfb-input" value={config.topK ?? ''} placeholder={String(DEFAULT_TOP_K)} aria-label={t('node.topK')} onChange={e => set({ topK: numberOrText(e.target.value) })} />
          </div>

          <div className="wfb-field">
            <label><InfoTip text={t('node.minScoreHint')} />{t('node.minScore')}</label>
            <input data-tour="knowledge-step.min-score" className="wfb-input" value={config.minScore ?? ''} placeholder="0" aria-label={t('node.minScore')} onChange={e => set({ minScore: numberOrText(e.target.value) })} />
          </div>
        </>
      )}

      {(operation === 'add' || operation === 'delete') && (
        <div className="wfb-field">
          <label><InfoTip text={t(operation === 'add' ? 'node.documentNameHint' : 'node.deleteNameHint')} />{t('node.documentName')}</label>
          <TemplateInput tour="knowledge-step.document-name" value={config.documentName ?? ''} onChange={documentName => set({ documentName })} context={context} placeholder="{{ input.fileName }}" ariaLabel={t('node.documentName')} />
        </div>
      )}

      {operation === 'add' && (
        <>
          <div className="wfb-field">
            <label><InfoTip text={t(`node.sourceHints.${source}`, { example: '{{ steps.download.result.ref }}' })} />{t('node.content')}</label>
            <div className="jdf-view" role="tablist" aria-label={t('node.content')}>
              {SOURCES.map(([mode, icon, tour]) => (
                <button key={mode} type="button" role="tab" data-tour={tour} aria-selected={source === mode} className={source === mode ? 'is-on' : ''} onClick={() => chooseSource(mode)}>
                  <Icon name={icon} size={16} />{t(`node.sources.${mode}`)}
                </button>
              ))}
            </div>
            {source === 'text' && (
              <TemplateInput tour="knowledge-step.text" value={config.text ?? ''} onChange={value => set({ text: value })} context={context} rows={4} placeholder="{{ steps.fetch.result.body }}" ariaLabel={t('node.sources.text')} />
            )}
            {source === 'upload' && (
              <FileField value={isFileRef(config.file) ? config.file : undefined} onChange={ref => set({ file: ref ?? '' })} hint={{ accept: KNOWLEDGE_FILE_ACCEPT, maxSizeMb: KNOWLEDGE_FILE_MAX_MB }} retentionDays={0} ariaLabel={t('node.sources.upload')} />
            )}
            {source === 'expression' && (
              <TemplateInput tour="knowledge-step.file" value={config.file ?? ''} onChange={file => set({ file })} context={context} rows={2} placeholder="{{ steps.download.result.ref }}" ariaLabel={t('node.sources.expression')} />
            )}
          </div>

          <label className="wfb-check mv-switch">
            <input data-tour="knowledge-step.replace" type="checkbox" checked={config.replace !== false} onChange={e => set({ replace: e.target.checked })} />
            <InfoTip text={t('node.replaceHint')} />
            <span>{t('node.replace')}</span>
          </label>
        </>
      )}

      {found && <span className="wfb-hint wfb-hint--problem">{t(`node.problems.${found.key}`, { ...found.values, name: step.stepName || step.key })}</span>}

      {!found && step.key && (
        <span className="wfb-hint">{t(`node.readElsewhere.${operation}`, { expression: knowledgeExpression(step.key, operation) })}</span>
      )}
    </>
  )
}

export default KnowledgeNodeEditor
