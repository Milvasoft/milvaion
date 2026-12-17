import { useMemo, useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import ModalPortal from '../../components/ModalPortal'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import { LaidOutForm } from '../PublicPages/FormRenderer'
import { fieldsFromSchema } from '../PublicPages/publicPage'
import { CONDITION_OPS, MAX_COLUMNS, MAX_STEPS, layoutFromFields, newSection, newStep, placeField, remove, shift, unplacedFields, update } from './formLayout'
import './FormLayoutDesigner.css'
import { readFormDraft } from './readFormDraft'
import useAssistantEditor from '../../hooks/useAssistantEditor'

const DRAG_TYPE = 'application/x-fulow-form-field'

/** Reads what is dragged: a placed field's path, or an unplaced field's name. */
function dragged(event) {
  try {
    const data = JSON.parse(event.dataTransfer.getData(DRAG_TYPE) || 'null')

    return data?.path ?? data?.name ?? null
  } catch {
    return null
  }
}

const startDrag = (event, data) => {
  event.dataTransfer.setData(DRAG_TYPE, JSON.stringify(data))
  event.dataTransfer.effectAllowed = 'move'
}

/** One placed field: its width, its control and when it is shown. */
function FieldRow({ entry, path, columns, fields, others, onChange, onRemove, onDrop }) {
  const { t } = useTranslation('formDesigner')
  const [over, setOver] = useState(false)
  const schemaField = fields.find(f => f.name === entry.name)
  const condition = entry.showWhen
  const id = `fld-${path.join('-')}`

  return (
    <li
      className={'fld-field' + (over ? ' is-over' : '')}
      draggable
      onDragStart={e => startDrag(e, { path })}
      onDragOver={e => { e.preventDefault(); setOver(true) }}
      onDragLeave={() => setOver(false)}
      onDrop={e => { e.preventDefault(); e.stopPropagation(); setOver(false); onDrop(dragged(e), path[2]) }}
    >
      <div className="fld-field-head">
        <Icon name="drag_indicator" size={18} className="fld-handle" />
        <span className="fld-field-name">{schemaField?.label ?? entry.name}</span>
        {schemaField && schemaField.label !== entry.name && <code className="fld-field-key">{entry.name}</code>}
        {!schemaField && <span className="fld-missing">{t('missing')}</span>}
        <button type="button" className="fld-icon-btn" onClick={onRemove} aria-label={t('removeField', { field: entry.name })}><Icon name="close" size={16} /></button>
      </div>
      <div className="fld-field-props">
        {columns > 1 && (
          <label className="fld-prop">
            <span>{t('span')}</span>
            <select className="form-input" value={entry.span ?? 1} onChange={e => onChange({ span: Number(e.target.value) })}>
              {Array.from({ length: columns }, (_, i) => <option key={i} value={i + 1}>{i + 1}</option>)}
            </select>
          </label>
        )}
        <label className="fld-prop">
          <span><InfoTip text={t('hints.control')} />{t('control')}</span>
          <select className="form-input" value={entry.control === 'file' ? 'file' : ''} onChange={e => onChange({ control: e.target.value || undefined })}>
            <option value="">{t('controls.auto')}</option>
            <option value="file">{t('controls.file')}</option>
          </select>
        </label>
        {entry.control === 'file' && (
          <>
            <label className="fld-prop fld-prop--grow">
              <span><InfoTip text={t('hints.accept')} />{t('accept')}</span>
              <input className="form-input" value={entry.accept ?? ''} onChange={e => onChange({ accept: e.target.value })} placeholder=".pdf,image/*" maxLength={200} />
            </label>
            <label className="fld-prop">
              <span>{t('maxSize')}</span>
              <input className="form-input fld-narrow" type="number" min={1} max={100} value={entry.maxSizeMb ?? ''} onChange={e => onChange({ maxSizeMb: e.target.value === '' ? undefined : Number(e.target.value) })} placeholder="10" />
            </label>
          </>
        )}
      </div>
      <div className="fld-field-props">
        <label className="fld-prop fld-prop--grow" htmlFor={`${id}-when`}>
          <span><InfoTip text={t('hints.showWhen')} />{t('showWhen')}</span>
          <select id={`${id}-when`} className="form-input" value={condition?.field ?? ''} onChange={e => onChange({ showWhen: e.target.value ? { field: e.target.value, op: condition?.op ?? 'equals', value: condition?.value ?? '' } : undefined })}>
            <option value="">{t('always')}</option>
            {others.map(name => <option key={name} value={name}>{fields.find(f => f.name === name)?.label ?? name}</option>)}
          </select>
        </label>
        {condition && (
          <>
            <label className="fld-prop">
              <span>{t('op')}</span>
              <select className="form-input" value={condition.op ?? 'equals'} onChange={e => onChange({ showWhen: { ...condition, op: e.target.value } })}>
                {CONDITION_OPS.map(op => <option key={op} value={op}>{t(`ops.${op}`)}</option>)}
              </select>
            </label>
            {(condition.op ?? 'equals') !== 'filled' && (condition.op ?? 'equals') !== 'empty' && (
              <label className="fld-prop fld-prop--grow">
                <span>{t('value')}</span>
                <ConditionValue source={fields.find(f => f.name === condition.field)} value={condition.value ?? ''} onChange={value => onChange({ showWhen: { ...condition, value } })} />
              </label>
            )}
          </>
        )}
      </div>
    </li>
  )
}

FieldRow.propTypes = {
  entry: PropTypes.object.isRequired,
  path: PropTypes.array.isRequired,
  columns: PropTypes.number.isRequired,
  fields: PropTypes.array.isRequired,
  others: PropTypes.array.isRequired,
  onChange: PropTypes.func.isRequired,
  onRemove: PropTypes.func.isRequired,
  onDrop: PropTypes.func.isRequired,
}

/** The value a condition compares with: the options of a list, yes or no for a check box, or free text. */
function ConditionValue({ source, value, onChange }) {
  const { t } = useTranslation('formDesigner')

  if (source?.control === 'select') {
    return (
      <select className="form-input" value={value} onChange={e => onChange(e.target.value)}>
        <option value="">—</option>
        {source.options.map((option, i) => <option key={i} value={typeof option === 'string' ? option : JSON.stringify(option)}>{String(option)}</option>)}
      </select>
    )
  }

  if (source?.control === 'checkbox') {
    return (
      <select className="form-input" value={value} onChange={e => onChange(e.target.value)}>
        <option value="true">{t('yes')}</option>
        <option value="false">{t('no')}</option>
      </select>
    )
  }

  return <input className="form-input" value={value} onChange={e => onChange(e.target.value)} maxLength={200} />
}

ConditionValue.propTypes = { source: PropTypes.object, value: PropTypes.string, onChange: PropTypes.func.isRequired }

/**
 * The layout of a form trigger, in a panel from the right: steps, sections with columns, the order of the fields
 * (drag them, or drag a field from the list of fields not placed yet), file fields and conditions. A preview shows
 * the form as visitors see it.
 */
function FormLayoutDesigner({ schema, value, onSave, onClose, onSchemaChange = null }) {
  const { t } = useTranslation('formDesigner')
  const fields = useMemo(() => fieldsFromSchema(schema), [schema])
  const names = useMemo(() => fields.map(f => f.name), [fields])
  const [layout, setLayout] = useState(() => value ?? layoutFromFields(names))
  const [tab, setTab] = useState('design')
  // The form the assistant proposed, shown in its own tab until it is accepted or discarded in the conversation.
  const [aiDraft, setAiDraft] = useState(null)
  const [applyError, setApplyError] = useState('')
  const assistantEditor = useAssistantEditor({
    kind: 'form',
    label: t('title'),
    getCurrent: () => JSON.stringify({ inputSchema: schema ?? null, layout: layout ?? null }),
    onDraft: (draft) => {
      const read = readFormDraft(draft, { schema, t: (key, values) => t(`aiDraft:${key}`, values) })

      setAiDraft(read.value ? read : null)
      if (read.value) setTab('draft')

      return read
    },
    onAccept: async () => {
      if (!aiDraft) return

      setApplyError('')

      try {
        if (aiDraft.diff.schemaChanged) await onSchemaChange(aiDraft.value.inputSchema)
        if (aiDraft.value.layout) setLayout(aiDraft.value.layout)
        setAiDraft(null)
        setTab('design')
      } catch {
        setApplyError(t('aiDraft:schemaSaveFailed'))
      }
    },
    onDiscard: () => {
      setAiDraft(null)
      setTab(current => (current === 'draft' ? 'design' : current))
    },
  })
  const [overSection, setOverSection] = useState(null)
  const unplaced = unplacedFields(layout, names)
  const placed = useMemo(() => layout.steps.flatMap(s => s.sections.flatMap(sec => sec.fields.map(f => f.name))), [layout])

  const drop = (from, to) => {
    if (from === null || from === undefined) return

    setLayout(l => placeField(l, from, to))
  }

  const addUnplaced = (name) => {
    const s = layout.steps.length - 1
    const sec = layout.steps[s].sections.length - 1

    setLayout(l => placeField(l, name, [s, sec, l.steps[s].sections[sec].fields.length]))
  }

  return (
    <ModalPortal>
      <div className={'modal-overlay fld-overlay' + (assistantEditor.attached ? ' fld-overlay--beside-assistant' : '')} onClick={e => { if (e.target === e.currentTarget) onClose() }}>
        <div className="modal-content mv-panel mv-panel--wide fld-panel" role="dialog" aria-label={t('title')}>
          <div className="modal-header">
            <h2><Icon name="dashboard_customize" size={22} /> {t('title')}</h2>
            <div className="fld-tabs" role="tablist">
              {['design', 'preview', ...(aiDraft ? ['draft'] : [])].map(key => (
                <button key={key} type="button" role="tab" aria-selected={tab === key} className={'fld-tab' + (tab === key ? ' is-active' : '')} onClick={() => setTab(key)}>{t(`tabs.${key}`)}</button>
              ))}
            </div>
            {onSchemaChange && assistantEditor.available && (
              <button type="button" className={'fld-ai-btn' + (assistantEditor.attached ? ' is-active' : '')} aria-pressed={assistantEditor.attached}
                onClick={() => (assistantEditor.attached ? assistantEditor.detach() : assistantEditor.attach())} title={t('aiDraft:formTitle')}>
                <Icon name="auto_awesome" size={16} /> {t('aiDraft:toolbar')}
              </button>
            )}
            <button className="modal-close-btn" onClick={onClose} aria-label={t('common:actions.close')}><Icon name="close" size={20} /></button>
          </div>

          <div className="modal-body">
            {applyError && <p className="aid-error" role="alert">{applyError}</p>}
            {tab === 'draft' && aiDraft ? (
              <div className="fld-preview">
                <p className="fld-muted">{t('aiDraft:draftPreview')}</p>
                <LaidOutForm schema={aiDraft.value.inputSchema} layout={aiDraft.value.layout} onSubmit={async () => ({ error: t('previewOnly') })} upload={async () => ({ error: t('previewOnly') })} />
              </div>
            ) : tab === 'preview' ? (
              <div className="fld-preview">
                <LaidOutForm schema={schema} layout={layout} onSubmit={async () => ({ error: t('previewOnly') })} upload={async () => ({ error: t('previewOnly') })} />
              </div>
            ) : (
              <div className="fld-design">
                <aside className="fld-palette">
                  <h3><InfoTip text={t('hints.unplaced')} />{t('unplaced')}</h3>
                  {names.length === 0 && <p className="fld-muted">{t('noSchema')}</p>}
                  {names.length > 0 && unplaced.length === 0 && <p className="fld-muted">{t('allPlaced')}</p>}
                  <ul>
                    {unplaced.map(name => (
                      <li key={name} className="fld-chip" draggable onDragStart={e => startDrag(e, { name })}>
                        <Icon name="drag_indicator" size={16} className="fld-handle" />
                        <span>{fields.find(f => f.name === name)?.label ?? name}</span>
                        <button type="button" className="fld-icon-btn" onClick={() => addUnplaced(name)} aria-label={t('addField', { field: name })}><Icon name="add" size={16} /></button>
                      </li>
                    ))}
                  </ul>
                </aside>

                <div className="fld-steps">
                  {layout.steps.map((step, s) => (
                    <section key={s} className="fld-step">
                      <div className="fld-step-head">
                        <span className="fld-step-number">{s + 1}</span>
                        <input className="form-input" value={step.title ?? ''} onChange={e => setLayout(l => update(l, [s], { title: e.target.value }))} placeholder={layout.steps.length > 1 ? t('stepTitle') : t('stepTitleSingle')} maxLength={200} aria-label={t('stepTitle')} />
                        <button type="button" className="fld-icon-btn" onClick={() => setLayout(l => shift(l, [s], -1))} disabled={s === 0} aria-label={t('moveUp')}><Icon name="arrow_upward" size={16} /></button>
                        <button type="button" className="fld-icon-btn" onClick={() => setLayout(l => shift(l, [s], 1))} disabled={s === layout.steps.length - 1} aria-label={t('moveDown')}><Icon name="arrow_downward" size={16} /></button>
                        <button type="button" className="fld-icon-btn" onClick={() => setLayout(l => remove(l, [s]))} disabled={layout.steps.length === 1} aria-label={t('removeStep')}><Icon name="delete" size={16} /></button>
                      </div>
                      {layout.steps.length > 1 && (
                        <textarea className="form-input fld-step-description" rows={2} value={step.description ?? ''} onChange={e => setLayout(l => update(l, [s], { description: e.target.value }))} placeholder={t('stepDescription')} maxLength={1000} />
                      )}

                      {step.sections.map((section, sec) => {
                        const key = `${s}-${sec}`

                        return (
                          <div
                            key={sec}
                            className={'fld-section' + (overSection === key ? ' is-over' : '')}
                            onDragOver={e => { e.preventDefault(); setOverSection(key) }}
                            onDragLeave={e => { if (!e.currentTarget.contains(e.relatedTarget)) setOverSection(null) }}
                            onDrop={e => { e.preventDefault(); setOverSection(null); drop(dragged(e), [s, sec, section.fields.length]) }}
                          >
                            <div className="fld-section-head">
                              <input className="form-input" value={section.title ?? ''} onChange={e => setLayout(l => update(l, [s, sec], { title: e.target.value }))} placeholder={t('sectionTitle')} maxLength={200} aria-label={t('sectionTitle')} />
                              <label className="fld-prop">
                                <span>{t('columns')}</span>
                                <select className="form-input" value={section.columns ?? 1} onChange={e => setLayout(l => update(l, [s, sec], { columns: Number(e.target.value) }))}>
                                  {Array.from({ length: MAX_COLUMNS }, (_, i) => <option key={i} value={i + 1}>{i + 1}</option>)}
                                </select>
                              </label>
                              <button type="button" className="fld-icon-btn" onClick={() => setLayout(l => shift(l, [s, sec], -1))} disabled={sec === 0} aria-label={t('moveUp')}><Icon name="arrow_upward" size={16} /></button>
                              <button type="button" className="fld-icon-btn" onClick={() => setLayout(l => shift(l, [s, sec], 1))} disabled={sec === step.sections.length - 1} aria-label={t('moveDown')}><Icon name="arrow_downward" size={16} /></button>
                              <button type="button" className="fld-icon-btn" onClick={() => setLayout(l => remove(l, [s, sec]))} disabled={step.sections.length === 1} aria-label={t('removeSection')}><Icon name="delete" size={16} /></button>
                            </div>
                            <input className="form-input fld-section-description" value={section.description ?? ''} onChange={e => setLayout(l => update(l, [s, sec], { description: e.target.value }))} placeholder={t('sectionDescription')} maxLength={1000} />
                            <ul className="fld-fields" style={{ '--fld-columns': section.columns ?? 1 }}>
                              {section.fields.map((entry, f) => (
                                <FieldRow
                                  key={entry.name}
                                  entry={entry}
                                  path={[s, sec, f]}
                                  columns={section.columns ?? 1}
                                  fields={fields}
                                  others={placed.filter(n => n !== entry.name)}
                                  onChange={changes => setLayout(l => update(l, [s, sec, f], changes))}
                                  onRemove={() => setLayout(l => remove(l, [s, sec, f]))}
                                  onDrop={(from, index) => drop(from, [s, sec, index])}
                                />
                              ))}
                            </ul>
                            {section.fields.length === 0 && <p className="fld-drop-hint">{t('dropHere')}</p>}
                          </div>
                        )
                      })}

                      <button type="button" className="dtl-btn dtl-btn--secondary dtl-btn--sm" onClick={() => setLayout(l => ({ ...l, steps: l.steps.map((st, i) => (i === s ? { ...st, sections: [...st.sections, newSection()] } : st)) }))}>
                        <Icon name="add" size={14} /> {t('addSection')}
                      </button>
                    </section>
                  ))}

                  <button type="button" className="dtl-btn dtl-btn--secondary" onClick={() => setLayout(l => ({ ...l, steps: [...l.steps, newStep()] }))} disabled={layout.steps.length >= MAX_STEPS}>
                    <Icon name="add" size={16} /> {t('addStep')}
                  </button>
                  {unplaced.length > 0 && <p className="fld-muted">{t('unplacedNote')}</p>}
                </div>
              </div>
            )}
          </div>

          <div className="modal-footer">
            <button type="button" className="wfd-btn" onClick={() => onSave(null)}>{t('reset')}</button>
            <span className="fld-spacer" />
            <button type="button" className="wfd-btn" onClick={onClose}>{t('common:actions.cancel')}</button>
            <button type="button" className="wfd-btn wfd-btn-primary" onClick={() => onSave(layout)}>{t('apply')}</button>
          </div>
        </div>
      </div>
    </ModalPortal>
  )
}

FormLayoutDesigner.propTypes = {
  schema: PropTypes.object,
  value: PropTypes.object,
  onSave: PropTypes.func.isRequired,
  onClose: PropTypes.func.isRequired,
  onSchemaChange: PropTypes.func,
}

export default FormLayoutDesigner
