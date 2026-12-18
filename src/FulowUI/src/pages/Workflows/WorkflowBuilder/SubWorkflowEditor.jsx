import { useContext, useEffect, useMemo, useState } from 'react'
import { Trans, useTranslation } from 'react-i18next'
import { FieldsContext } from './stepFields'
import { Link } from 'react-router-dom'
import Icon from '../../../components/Icon'
import InfoTip from '../../../components/InfoTip'
import Select from '../../../components/Select'
import workflowService from '../../../services/workflowService'
import InputEditor from './InputEditor'
import { TemplateInput } from './ExpressionField'
import useExpressionPreview from './useExpressionPreview'
import { MAX_CONCURRENCY, NODE_TYPE } from './workflowDoc'
import { schemaFields } from './inputSchema'
import { useWorkflow } from '../workflowLookup'
import { itemsSummary, schemaOfVersion, versionsOf } from '../subWorkflows'

/**
 * The list of a ForEach, evaluated against the last run: how many items, and the first one, which
 * stands in for `item` in the input.
 */
function ItemsField({ step, config, context, onConfig, onItemSample }) {
  const { t } = useTranslation('builder')
  // The list is read before there is an item: its picker offers no item or index.
  const sources = useContext(FieldsContext)
  const withoutItem = useMemo(() => sources.filter(source => !source.isItem), [sources])
  const items = typeof config.items === 'string' ? config.items : ''
  const contextJson = useMemo(() => context && items.trim() ? JSON.stringify({ ...context, missing: undefined }) : null, [context, items])
  const preview = useExpressionPreview(items, contextJson)
  // Without a last run there is nothing to evaluate against.
  const summary = itemsSummary(items, context ? preview : null)

  useEffect(() => {
    onItemSample(summary.first)
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [JSON.stringify(summary.first ?? null)])

  return (
    <>
      <div className="wfb-field">
        <label>{t('subWorkflow.items')}</label>
        <FieldsContext.Provider value={withoutItem}>
          <TemplateInput
            tour="subworkflow.items"
            value={items}
            onChange={value => onConfig({ ...config, items: value })}
            context={null}
            placeholder="{{ steps.load.result.orders }}"
            ariaLabel={t('subWorkflow.items')}
          />
        </FieldsContext.Provider>
        <span className={`wfb-hint${summary.problem ? ' wfb-hint--problem' : ''}`}>{summary.text}</span>
      </div>

      <div className="wfb-field">
        <label htmlFor={`concurrency-${step.tempId}`}><InfoTip text={t('subWorkflow.concurrencyHint', { max: MAX_CONCURRENCY })} />{t('subWorkflow.concurrency')}</label>
        <input
          data-tour="subworkflow.concurrency"
          id={`concurrency-${step.tempId}`}
          className="wfb-input"
          type="number"
          min={1}
          max={MAX_CONCURRENCY}
          value={config.concurrency ?? 5}
          onChange={e => onConfig({ ...config, concurrency: e.target.value === '' ? 5 : Number(e.target.value) })}
        />
      </div>
    </>
  )
}

/**
 * The workflow a SubWorkflow or ForEach step runs, which version, and the input of the run it
 * starts: once, or once for every item. The input is edited like a Task's, with the fields of
 * that version's input schema; in a ForEach it also reads `item` and `index`.
 */
function SubWorkflowEditor({ step, workflowId, onChange, context, itemContext = context, onItemSample = () => {} }) {
  const { t } = useTranslation('builder')
  const config = step.config ?? {}
  const forEach = step.nodeType === NODE_TYPE.forEach
  // A ForEach runs either the steps inside its box or another workflow for every item.
  const inBox = forEach && config.body != null
  const [workflows, setWorkflows] = useState(null)
  const target = useWorkflow(config.workflowId || null)

  useEffect(() => {
    let active = true

    workflowService.getAll({ rowCount: 1000 })
      .then(r => { if (active) setWorkflows((r?.data ?? []).filter(w => w.id !== workflowId).sort((a, b) => a.name.localeCompare(b.name))) })
      .catch(() => { if (active) setWorkflows([]) })

    return () => { active = false }
  }, [workflowId])

  const setConfig = (next) => {
    // A ForEach keeps its list and concurrency when another workflow is picked.
    const clean = forEach ? { items: config.items ?? '', concurrency: config.concurrency ?? 5, ...(inBox ? { body: config.body } : {}), ...next } : { ...next }

    if (clean.version == null) delete clean.version

    onChange({ config: clean })
  }

  // Switching to another workflow drops the steps inside the box (the document does that); back, the box starts empty.
  const setMode = (box) => onChange({
    config: box
      ? { items: config.items ?? '', concurrency: config.concurrency ?? 5, body: {} }
      : { items: config.items ?? '', concurrency: config.concurrency ?? 5, workflowId: '' },
  })

  const schema = inBox ? null : schemaOfVersion(target, config.version ?? null)
  const fields = schemaFields(schema)
  const known = workflows?.some(w => w.id === config.workflowId)

  return (
    <>
      {forEach && (
        <div className="wfb-field">
          <label><InfoTip text={t('subWorkflow.modeHint')} />{t('subWorkflow.mode')}</label>
          <div className="wfb-segmented" role="radiogroup" aria-label={t('subWorkflow.mode')}>
            <button data-tour="subworkflow.steps-inside" type="button" role="radio" aria-checked={inBox} className={inBox ? 'is-active' : ''} onClick={() => !inBox && setMode(true)}>
              <Icon name="select_all" size={14} /> {t('subWorkflow.modeBox')}
            </button>
            <button data-tour="subworkflow.other-workflow" type="button" role="radio" aria-checked={!inBox} className={!inBox ? 'is-active' : ''} onClick={() => inBox && setMode(false)}>
              <Icon name="account_tree" size={14} /> {t('subWorkflow.modeWorkflow')}
            </button>
          </div>
        </div>
      )}

      {!inBox && (
      <div className="wfb-field">
        <label htmlFor={`subworkflow-${step.tempId}`}>{t('subWorkflow.workflow')}</label>
        <Select
          data-tour="subworkflow.workflow"
          id={`subworkflow-${step.tempId}`}
          className="wfb-select"
          value={config.workflowId || ''}
          onChange={e => setConfig({ workflowId: e.target.value })}
          aria-label={t('subWorkflow.workflowToRun')}
        >
          <option value="">{t('subWorkflow.selectWorkflow')}</option>
          {config.workflowId && !known && workflows && <option value={config.workflowId}>{target?.name ?? t('subWorkflow.unlisted')}</option>}
          {(workflows ?? []).map(w => (
            <option key={w.id} value={w.id}>{w.isActive ? w.name : t('subWorkflow.inactiveOption', { name: w.name })}</option>
          ))}
        </Select>
        {workflows === null && <span className="wfb-hint">{t('subWorkflow.loading')}</span>}
        {target && !target.isActive && <span className="wfb-hint wfb-hint--problem">{t('subWorkflow.inactive')}</span>}
        {target === null && config.workflowId && <span className="wfb-hint wfb-hint--problem">{t('subWorkflow.unreadable')}</span>}
        {target && (
          <Link data-tour="subworkflow.open" className="wfb-hint" to={`/workflows/${target.id}`} target="_blank" rel="noreferrer">
            <Icon name="open_in_new" size={12} /> {t('subWorkflow.open', { name: target.name })}
          </Link>
        )}
      </div>
      )}

      {!inBox && config.workflowId && (
        <div className="wfb-field">
          <label htmlFor={`subworkflow-version-${step.tempId}`}><InfoTip text={t('subWorkflow.versionHint')} />{t('subWorkflow.version')}</label>
          <Select
            data-tour="subworkflow.version"
            id={`subworkflow-version-${step.tempId}`}
            className="wfb-select"
            value={config.version == null ? '' : String(config.version)}
            onChange={e => setConfig({ ...config, version: e.target.value === '' ? null : Number(e.target.value) })}
            aria-label={t('subWorkflow.versionToRun')}
          >
            <option value="">{target ? t('subWorkflow.publishedNow', { version: target.version }) : t('subWorkflow.published')}</option>
            {versionsOf(target).map(v => <option key={v} value={v}>{v === target?.version ? t('subWorkflow.versionPublished', { version: v }) : t('subWorkflow.versionN', { version: v })}</option>)}
            {config.version != null && !versionsOf(target).includes(config.version) && <option value={config.version}>{t('subWorkflow.versionN', { version: config.version })}</option>}
          </Select>
        </div>
      )}

      {forEach && <ItemsField step={step} config={config} context={context} onConfig={setConfig} onItemSample={onItemSample} />}

      <InputEditor
        text={step.inputText}
        onChange={text => onChange({ inputText: text })}
        context={forEach ? itemContext : context}
        schemaFields={fields}
        emptyNote={forEach
          ? t('subWorkflow.emptyEach', { example: '{ "item": … }' })
          : schema ? t('subWorkflow.emptyWithSchema') : t('subWorkflow.empty')}
        title={forEach ? t('subWorkflow.inputEach') : t('subWorkflow.inputRun')}
        hint={inBox
          ? t('subWorkflow.hintBox', { item: '{{ item }}', index: '{{ index }}', input: '{{ input }}' })
          : forEach
            ? t('subWorkflow.hintEach', { item: '{{ item }}', index: '{{ index }}' })
            : t('subWorkflow.hintRun')}
      />
      {schema?.required?.length > 0 && (
        <span className="wfb-hint">{t('subWorkflow.required', { fields: schema.required.join(', ') })}</span>
      )}

      <span className="wfb-hint">
        {forEach
          ? <Trans t={t} i18nKey="subWorkflow.resultEach" components={{ code: <code>{`{{ steps.${step.key || 'key'}.result[0] }}`}</code> }} />
          : <Trans t={t} i18nKey="subWorkflow.resultRun" components={{ code: <code>{`{{ steps.${step.key || 'key'}.result.<key> }}`}</code> }} />}
      </span>
    </>
  )
}

export default SubWorkflowEditor
