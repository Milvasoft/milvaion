import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import PropTypes from 'prop-types'
import { Link, useLocation, useNavigate, useParams } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import appService from '../../services/appService'
import workflowService from '../../services/workflowService'
import { jobService } from '../../services/jobService'
import roleService from '../../services/roleService'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import Select from '../../components/Select'
import Modal from '../../components/Modal'
import { useModal } from '../../hooks/useModal'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour, setTourRequirements } from '../../utils/tour'
import ReactGridLayout, { noCompactor, useContainerWidth } from 'react-grid-layout'
import 'react-grid-layout/css/styles.css'
import 'react-resizable/css/styles.css'
import AppView from './AppView'
import CodeEditor from '../../components/CodeEditor'
import {
  ACCESS_KINDS, CHART_TYPES, COMPONENT_TYPES, GRID_COLUMNS, MAX_COMPONENTS, MAX_ROWS, ROW_HEIGHT, clampRows, SOURCE_KINDS, TEXT_VARIANTS, TOOL_SOURCES, pinnedComponent,
  appUrl, applyLayout, clampWidth, cleanComponents, embedFrame, newComponent, pageProblems, placeComponents,
  removeComponent, settle, sortByPlace, splitList, startsRuns, targetPatch, targetValue, typeInfo, updateComponent, hasTarget,
} from './appModel'
import { CODE_TEMPLATES, bridgeCompletions } from './codeFrame'
import CodePreview from './CodePreview'
// The address dialog and panels reuse the list pages' styles (scoped under .role-list and .api-key-list).
import '../UserManagement/RoleList.css'
import '../UserManagement/ApiKeyList.css'
import './AppDesigner.css'
import { readAppDraft } from './appAiDraft'
import useAssistantEditor from '../../hooks/useAssistantEditor'
import useDataChanged from '../../hooks/useDataChanged'
import ChangedNotice from '../../components/ChangedNotice'

const NEW_TYPE = 'application/x-fulow-app-component'
/** The gap between components in pixels, the same as on the page (1rem). */
const GAP = 16
const DROP_ID = '__new__'

/**
 * The designer's grid: components are dragged anywhere and resized from their edges and corners. Others move out of
 * the way; nothing is pulled up, so a component stays where it is put. A component dragged in from the palette lands
 * where it is dropped.
 */
function DesignGrid({ cells, dragging, onChange, onDropNew, onMoving, empty }) {
  const { width, containerRef, mounted } = useContainerWidth()
  const layout = useMemo(() => cells.map(({ component: c }) => ({ i: c.id, x: c.x, y: c.y, w: c.width, h: c.height, minH: 1, maxH: MAX_ROWS })), [cells])

  // Where each component was saved, and the one being dragged or resized: the grid settles the others around it.
  const anchors = useRef(new Map())
  anchors.current = new Map(layout.map(item => [item.i, item.y]))
  const active = useRef(null)
  const compactor = useMemo(() => ({ ...noCompactor, compact: (items) => settle(items, anchors.current, active.current ?? DROP_ID) }), [])
  // While dragging near the top or the bottom of the window, the page scrolls, faster the closer the pointer is.
  const pointer = useRef(null)
  const scroller = useRef(null)
  const stopScroll = () => { clearInterval(scroller.current); scroller.current = null; pointer.current = null }
  const startScroll = () => {
    const area = scrollParent(containerRef.current)

    stopScroll()
    scroller.current = setInterval(() => {
      const y = pointer.current
      if (y === null) return

      const edge = 80
      const step = y < edge ? -Math.ceil((edge - y) / 4) : y > window.innerHeight - edge ? Math.ceil((y - window.innerHeight + edge) / 4) : 0
      if (step) area.scrollBy(0, step)
    }, 16)
  }
  useEffect(() => stopScroll, [])

  const begin = (item, drag) => { active.current = item?.i ?? null; onMoving(true); if (drag) startScroll() }
  const end = (next) => { stopScroll(); active.current = null; onChange(next); onMoving(false) }
  const track = (...args) => { const e = args[4]; if (e && 'clientY' in e) pointer.current = e.clientY }
  const size = dragging ? typeInfo(dragging) : null
  const rows = cells.reduce((max, { component: c }) => Math.max(max, c.y + c.height), 0)

  return (
    <div ref={containerRef} className="ad-grid" style={{ minHeight: (rows + 6) * (ROW_HEIGHT + GAP) }}>
      {empty}
      {mounted && (
        <ReactGridLayout
          width={width}
          layout={layout}
          compactor={compactor}
          gridConfig={{ cols: GRID_COLUMNS, rowHeight: ROW_HEIGHT, margin: [GAP, GAP], containerPadding: [0, 0] }}
          dragConfig={{ enabled: true, cancel: '.ad-nodrag', threshold: 4, enableUserSelectHack: false }}
          resizeConfig={{ enabled: true, handles: ['s', 'e', 'w', 'se', 'sw'] }}
          dropConfig={{ enabled: true, defaultItem: { w: size?.width ?? 4, h: size?.rows ?? 4 }, onDragOver: () => (size ? { w: size.width, h: size.rows } : false) }}
          droppingItem={{ i: DROP_ID, x: 0, y: 0, w: size?.width ?? 4, h: size?.rows ?? 4 }}
          onDragStart={(_, item) => begin(item, true)}
          onDrag={track}
          onResizeStart={(_, item) => begin(item, false)}
          onDragStop={end}
          onResizeStop={end}
          onDrop={(next, item) => { active.current = null; if (item) onDropNew(next.filter(i => i.i !== DROP_ID), item) }}
        >
          {cells.map(({ component, render }) => <div key={component.id} className="ad-item">{render()}</div>)}
        </ReactGridLayout>
      )}
    </div>
  )
}

/** The nearest element around `node` that scrolls, or the page. */
function scrollParent(node) {
  for (let el = node?.parentElement; el; el = el.parentElement) {
    const { overflowY } = getComputedStyle(el)
    if ((overflowY === 'auto' || overflowY === 'scroll') && el.scrollHeight > el.clientHeight) return el
  }

  return window
}

DesignGrid.propTypes = {
  cells: PropTypes.arrayOf(PropTypes.shape({ component: PropTypes.object.isRequired, render: PropTypes.func.isRequired })).isRequired,
  dragging: PropTypes.string,
  onChange: PropTypes.func.isRequired,
  onDropNew: PropTypes.func.isRequired,
  onMoving: PropTypes.func.isRequired,
  empty: PropTypes.node,
}

/** The axios calls of the preview, answered as the published page's are: `{ status, ok, data }`. */
const wrap = async (request) => {
  try {
    return { status: 200, ok: true, data: await request }
  } catch (error) {
    return { status: error?.response?.status ?? 0, ok: false, data: error?.response?.data ?? null }
  }
}

function Field({ id, label, hint, children }) {
  return (
    <div className="form-group">
      <label htmlFor={id}>{hint && <InfoTip text={hint} />}{label}</label>
      {children}
    </div>
  )
}

Field.propTypes = { id: PropTypes.string, label: PropTypes.string.isRequired, hint: PropTypes.string, children: PropTypes.node }

/** A workflow or a job of the project; `onChange` gets a patch that sets one and clears the other. */
function TargetSelect({ id, item, targets, onChange }) {
  const { t } = useTranslation('apps')

  return (
    <Select id={id} value={targetValue(item)} onChange={(e) => onChange(targetPatch(e.target.value))} placeholder={t('settings.chooseTarget')}>
      <option value="">{t('settings.chooseTarget')}</option>
      {targets.workflows.map(w => <option key={w.id} value={`w:${w.id}`} data-icon="account_tree" data-description={t('settings.kindWorkflow')}>{w.name}</option>)}
      {targets.jobs.map(j => <option key={j.id} value={`j:${j.id}`} data-icon="work" data-description={t('settings.kindJob')}>{j.displayName}</option>)}
    </Select>
  )
}

const targetsShape = PropTypes.shape({ workflows: PropTypes.array.isRequired, jobs: PropTypes.array.isRequired })

TargetSelect.propTypes = { id: PropTypes.string, item: PropTypes.object, targets: targetsShape.isRequired, onChange: PropTypes.func.isRequired }

/** The JSON input of a button, kept as text while it is being typed. */
function InputEditor({ value, onChange }) {
  const { t } = useTranslation('apps')
  const [text, setText] = useState(() => JSON.stringify(value ?? {}, null, 2))
  const [bad, setBad] = useState(false)

  const change = (next) => {
    setText(next)

    try {
      const parsed = next.trim() ? JSON.parse(next) : {}

      if (parsed === null || typeof parsed !== 'object' || Array.isArray(parsed)) throw new Error('not an object')

      setBad(false)
      onChange(parsed)
    } catch {
      setBad(true)
    }
  }

  return (
    <>
      <textarea id="appInput" className={'form-input ad-code' + (bad ? ' is-invalid' : '')} rows={6} value={text} onChange={(e) => change(e.target.value)} spellCheck={false} />
      {bad && <span className="ad-field-error" role="alert">{t('settings.inputInvalid')}</span>}
    </>
  )
}

InputEditor.propTypes = { value: PropTypes.object, onChange: PropTypes.func.isRequired }

/** The settings of one component, in a panel on the right. */
/** The workflows and jobs code starts by name: fulow.run('name', input). */
function ActionsEditor({ actions, targets, onChange }) {
  const { t } = useTranslation('apps')
  const list = actions ?? []
  const change = (index, patch) => onChange(list.map((a, i) => (i === index ? { ...a, ...patch } : a)))

  return (
    <div className="ad-action-list">
      {list.map((a, i) => (
        <div key={i} className="ad-action">
          <input className="form-input ad-action-name" aria-label={t('settings.actionName')} placeholder={t('settings.actionName')} maxLength={40}
            value={a.name ?? ''} onChange={(e) => change(i, { name: e.target.value.replace(/\s/g, '') })} />
          <TargetSelect id={`appAction${i}`} item={a} targets={targets} onChange={(patch) => change(i, patch)} />
          <label className="ad-check ad-action-wait">
            <input type="checkbox" aria-label={t('settings.wait')} checked={a.waitForResult !== false} onChange={(e) => change(i, { waitForResult: e.target.checked ? undefined : false })} />
            {t('settings.actionWait')}
          </label>
          <button type="button" className="ad-icon-btn" aria-label={t('settings.removeAction')} title={t('settings.removeAction')} onClick={() => onChange(list.filter((_, j) => j !== i))}>
            <Icon name="close" size={14} />
          </button>
        </div>
      ))}
      <button type="button" className="btn-cancel ad-add-action" onClick={() => onChange([...list, { name: `action${list.length + 1}`, workflowId: null, jobId: null }])}>
        <Icon name="add" size={16} /> {t('settings.addAction')}
      </button>
    </div>
  )
}

ActionsEditor.propTypes = { actions: PropTypes.array, targets: targetsShape.isRequired, onChange: PropTypes.func.isRequired }

function ComponentPanel({ component, components, targets, client, onChange, onRemove, onClose }) {
  const { t } = useTranslation('apps')
  const c = component
  const set = (patch) => onChange(c.id, patch)
  const setSource = (patch) => set({ source: { ...c.source, ...patch } })
  const runners = components.filter(o => o.id !== c.id && startsRuns(o))
  const waits = c.type === 'form' || c.type === 'button'
  const codeWaits = c.type === 'code' && hasTarget(c)
  const sourced = c.type === 'table' || c.type === 'chart' || c.type === 'code'

  return (
    <div className="modal-overlay ad-overlay" onClick={(e) => { if (e.target === e.currentTarget) onClose() }}>
      <div className="modal-content mv-panel ad-panel" role="dialog" aria-modal="true" data-tour-scope="apps.component" aria-label={t(`types.${c.type}`)}>
        <div className="modal-header">
          <h2><Icon name={typeInfo(c.type).icon} size={20} /> {t(`types.${c.type}`)} <code className="ad-id">{c.id}</code></h2>
          <button className="modal-close-btn" onClick={onClose} aria-label={t('common:actions.close')}><Icon name="close" size={20} /></button>
        </div>

        <div className="modal-body">
          <Field id="appTitle" label={t('settings.title')} hint={t('settings.titleHint')}>
            <input id="appTitle" className="form-input" maxLength={200} value={c.title ?? ''} onChange={(e) => set({ title: e.target.value })} />
          </Field>

          <Field id="appWidth" label={t('settings.width', { width: c.width, columns: GRID_COLUMNS })} hint={t('settings.widthHint')}>
            <input id="appWidth" type="range" min={1} max={GRID_COLUMNS} value={c.width} onChange={(e) => set({ width: clampWidth(e.target.value) })} />
          </Field>

          {c.type === 'text' && (
            <>
              <Field id="appVariant" label={t('settings.variant')}>
                <Select id="appVariant" value={c.variant ?? 'body'} onChange={(e) => set({ variant: e.target.value })}>
                  {TEXT_VARIANTS.map(v => <option key={v} value={v}>{t(`variants.${v}`)}</option>)}
                </Select>
              </Field>
              <Field id="appText" label={t('settings.text')}>
                <textarea id="appText" className="form-input" rows={5} maxLength={5000} value={c.text ?? ''} onChange={(e) => set({ text: e.target.value })} />
              </Field>
            </>
          )}

          {c.type === 'code' && (
            <Field id="appCode" label={t('settings.code')} hint={t('settings.codeHint')}>
              <div className="ad-code-editor">
                <CodeEditor id="appCode" kind="html" value={c.code ?? ''} onChange={(code) => set({ code })} ariaLabel={t('settings.code')}
                  title={`${t('types.code')} · ${c.title || c.id}`} completions={bridgeCompletions(c.actions)} expandLabel={t('settings.openEditor')}
                  aside={<CodePreview component={c} client={client} />} />
              </div>
            </Field>
          )}

          {c.type === 'code' && (
            <Field id="appTemplate" label={t('settings.template')} hint={t('settings.templateHint')}>
              <Select id="appTemplate" value="" onChange={(e) => { if (e.target.value) set({ code: CODE_TEMPLATES[e.target.value] }) }} placeholder={t('settings.chooseTemplate')}>
                <option value="">{t('settings.chooseTemplate')}</option>
                {Object.keys(CODE_TEMPLATES).map(k => <option key={k} value={k}>{t(`templates.${k}`)}</option>)}
              </Select>
            </Field>
          )}

          {(c.type === 'form' || c.type === 'button' || c.type === 'runs' || c.type === 'code') && (
            <Field id="appWorkflow" label={t('settings.target')} hint={t(`settings.workflowHint.${c.type}`)}>
              <TargetSelect id="appWorkflow" item={c} targets={targets} onChange={set} />
            </Field>
          )}

          {waits && (
            <>
              <Field id="appLabel" label={t('settings.label')} hint={t('settings.labelHint')}>
                <input id="appLabel" className="form-input" maxLength={50} value={c.label ?? ''} onChange={(e) => set({ label: e.target.value })} />
              </Field>
              <Field id="appConfirm" label={t('settings.confirm')} hint={t('settings.confirmHint')}>
                <input id="appConfirm" className="form-input" maxLength={500} value={c.confirm ?? ''} onChange={(e) => set({ confirm: e.target.value })} />
              </Field>
            </>
          )}

          {c.type === 'button' && (
            <Field id="appInput" label={t('settings.input')} hint={t('settings.inputHint')}>
              <InputEditor value={c.input} onChange={(input) => set({ input })} />
            </Field>
          )}

          {(waits || codeWaits) && (
            <>
              <label className="ad-check mv-switch">
                <input type="checkbox" aria-label={t('settings.wait')} checked={!!c.waitForResult} onChange={(e) => set({ waitForResult: e.target.checked })} />
                <InfoTip text={t('settings.waitHint')} />{t('settings.wait')}
              </label>
              {c.waitForResult && (
                <Field id="appTimeout" label={t('settings.timeout')} hint={t('settings.timeoutHint')}>
                  <input id="appTimeout" type="number" min={1} max={60} className="form-input" value={c.timeoutSeconds ?? ''} placeholder="30"
                    onChange={(e) => set({ timeoutSeconds: e.target.value === '' ? null : Number(e.target.value) })} />
                </Field>
              )}
            </>
          )}

          {sourced && (
            <>
              <Field id="appSource" label={t('settings.source')} hint={t(c.type === 'code' ? 'settings.codeSourceHint' : 'settings.sourceHint')}>
                <Select id="appSource" value={c.source?.kind ?? (c.type === 'code' ? '' : 'lastRun')} onChange={(e) => set({ source: e.target.value ? { kind: e.target.value } : null })}>
                  {c.type === 'code' && <option value="">{t('sources.none')}</option>}
                  {SOURCE_KINDS.map(k => <option key={k} value={k}>{t(`sources.${k}`)}</option>)}
                </Select>
              </Field>

              {c.source?.kind === 'lastRun' && (
                <Field id="appSourceWorkflow" label={t('settings.target')}>
                  <TargetSelect id="appSourceWorkflow" item={c.source} targets={targets} onChange={setSource} />
                </Field>
              )}

              {c.source?.kind === 'component' && (
                <Field id="appSourceComponent" label={t('settings.sourceComponent')}>
                  <Select id="appSourceComponent" value={c.source.componentId ?? ''} onChange={(e) => setSource({ componentId: e.target.value || null })}>
                    <option value="">{t('settings.chooseComponent')}</option>
                    {runners.map(o => <option key={o.id} value={o.id}>{o.title || o.id}</option>)}
                  </Select>
                </Field>
              )}

              {c.source?.kind === 'tool' && (
                <>
                  <Field id="appSourceTool" label={t('settings.tool')} hint={t('settings.toolHint')}>
                    <Select id="appSourceTool" value={c.source.tool ?? ''} onChange={(e) => setSource({ tool: e.target.value || null })}>
                      <option value="">{t('sources.none')}</option>
                      {TOOL_SOURCES.map(name => <option key={name} value={name}>{name}</option>)}
                    </Select>
                  </Field>
                  <Field id="appSourceArgs" label={t('settings.toolArguments')} hint={t('settings.toolArgumentsHint')}>
                    <textarea id="appSourceArgs" className="form-input" rows={3} value={c.source.arguments ?? ''} onChange={(e) => setSource({ arguments: e.target.value })} />
                  </Field>
                </>
              )}

              {c.source?.kind === 'kv' && (
                <>
                  <Field id="appSourceNs" label={t('settings.namespace')} hint={t('settings.namespaceHint')}>
                    <input id="appSourceNs" className="form-input" value={c.source.namespace ?? ''} onChange={(e) => setSource({ namespace: e.target.value })} />
                  </Field>
                  <Field id="appSourceKey" label={t('settings.key')}>
                    <input id="appSourceKey" className="form-input" value={c.source.key ?? ''} onChange={(e) => setSource({ key: e.target.value })} />
                  </Field>
                </>
              )}
            </>
          )}

          {c.type === 'kv' && (
            <>
              <Field id="appNs" label={t('settings.namespace')} hint={t('settings.namespaceHint')}>
                <input id="appNs" className="form-input" value={c.namespace ?? ''} onChange={(e) => set({ namespace: e.target.value })} />
              </Field>
              <Field id="appKey" label={t('settings.key')}>
                <input id="appKey" className="form-input" value={c.key ?? ''} onChange={(e) => set({ key: e.target.value })} />
              </Field>
            </>
          )}

          {c.type !== 'text' && c.type !== 'runs' && (c.type !== 'code' || c.source?.kind) && (
            <Field id="appPath" label={t('settings.path')} hint={t('settings.pathHint')}>
              <input id="appPath" className="form-input" placeholder="items" value={c.path ?? ''} onChange={(e) => set({ path: e.target.value })} />
            </Field>
          )}

          {c.type === 'table' && (
            <Field id="appColumns" label={t('settings.columns')} hint={t('settings.columnsHint')}>
              <input id="appColumns" className="form-input" value={(c.columns ?? []).join(', ')} onChange={(e) => set({ columns: splitList(e.target.value) })} />
            </Field>
          )}

          {c.type === 'chart' && (
            <>
              <Field id="appChartType" label={t('settings.chartType')}>
                <Select id="appChartType" value={c.chartType ?? 'bar'} onChange={(e) => set({ chartType: e.target.value })}>
                  {CHART_TYPES.map(k => <option key={k} value={k}>{t(`charts.${k}`)}</option>)}
                </Select>
              </Field>
              <Field id="appX" label={t('settings.xField')} hint={t('settings.xFieldHint')}>
                <input id="appX" className="form-input" value={c.xField ?? ''} onChange={(e) => set({ xField: e.target.value })} />
              </Field>
              <Field id="appY" label={t('settings.yFields')} hint={t('settings.yFieldsHint')}>
                <input id="appY" className="form-input" value={(c.yFields ?? []).join(', ')} onChange={(e) => set({ yFields: splitList(e.target.value) })} />
              </Field>
            </>
          )}

          {c.type === 'code' && (
            <Field id="appActions" label={t('settings.actions')} hint={t('settings.actionsHint')}>
              <ActionsEditor actions={c.actions} targets={targets} onChange={(actions) => set({ actions })} />
            </Field>
          )}

          <Field id="appHeight" label={t('settings.height')} hint={t('settings.heightHint', { max: MAX_ROWS, row: ROW_HEIGHT })}>
            <input id="appHeight" type="number" min={1} max={MAX_ROWS} className="form-input" value={c.height ?? ''}
              onChange={(e) => set({ height: clampRows(e.target.value) ?? 1 })} />
          </Field>
          <label className="ad-check mv-switch">
            <input type="checkbox" checked={!!c.autoHeight} onChange={(e) => set({ autoHeight: e.target.checked || null })} />
            <InfoTip text={t('settings.autoHeightHint')} />
            {t('settings.autoHeight')}
          </label>

          {c.type === 'runs' && (
            <Field id="appLimit" label={t('settings.limit')}>
              <input id="appLimit" type="number" min={1} max={50} className="form-input" value={c.limit ?? 10} onChange={(e) => set({ limit: Number(e.target.value) || 10 })} />
            </Field>
          )}
        </div>

        <div className="modal-footer">
          <button type="button" className="btn-cancel ad-remove" onClick={() => onRemove(c.id)}><Icon name="delete" size={16} /> {t('designer.remove')}</button>
          <button type="button" className="btn-submit" onClick={onClose}>{t('common:actions.close')}</button>
        </div>
      </div>
    </div>
  )
}

ComponentPanel.propTypes = {
  component: PropTypes.object.isRequired,
  components: PropTypes.array.isRequired,
  targets: targetsShape.isRequired,
  client: PropTypes.object.isRequired,
  onChange: PropTypes.func.isRequired,
  onRemove: PropTypes.func.isRequired,
  onClose: PropTypes.func.isRequired,
}

/** Who may open the app, whether its address answers, and the address itself. */
function SettingsPanel({ app, path, published, onChange, onRotate, onClose }) {
  const { t } = useTranslation('apps')
  const [roles, setRoles] = useState(null)
  const [copied, setCopied] = useState('')
  const url = path ? appUrl(path) : ''

  const copy = async (what, text) => {
    try {
      await navigator.clipboard.writeText(text)
      setCopied(what)
    } catch {
      setCopied('')
    }
  }

  useEffect(() => {
    let active = true

    roleService.getAll({ rowCount: 500 })
      .then(r => { if (active) setRoles((r?.data?.data ?? r?.data ?? []).map(role => role.name).filter(Boolean)) })
      .catch(() => { if (active) setRoles([]) })

    return () => { active = false }
  }, [])

  const toggleRole = (name) => onChange({ roles: app.roles.includes(name) ? app.roles.filter(r => r !== name) : [...app.roles, name] })

  return (
    <div className="modal-overlay ad-overlay" onClick={(e) => { if (e.target === e.currentTarget) onClose() }}>
      <div className="modal-content mv-panel ad-panel" role="dialog" aria-modal="true" data-tour-scope="apps.settings-form" aria-label={t('settings.appTitle')}>
        <div className="modal-header">
          <h2><Icon name="tune" size={20} /> {t('settings.appTitle')}</h2>
          <button className="modal-close-btn" onClick={onClose} aria-label={t('common:actions.close')}><Icon name="close" size={20} /></button>
        </div>

        <div className="modal-body">
          <Field id="appName" label={t('form.name')}>
            <input id="appName" className="form-input" maxLength={100} value={app.name} onChange={(e) => onChange({ name: e.target.value })} />
          </Field>
          <Field id="appDesc" label={t('common:fields.description')} hint={t('form.descriptionHint')}>
            <textarea id="appDesc" className="form-input" rows={3} maxLength={1000} value={app.description ?? ''} onChange={(e) => onChange({ description: e.target.value })} />
          </Field>

          <label className="ad-check mv-switch">
            <input type="checkbox" aria-label={t('settings.published')} checked={app.isPublished} onChange={(e) => onChange({ isPublished: e.target.checked })} />
            <InfoTip text={t('settings.publishedHint')} />{t('settings.published')}
          </label>

          <label className="ad-check mv-switch">
            <input type="checkbox" aria-label={t('settings.fullPage')} checked={!!app.fullPage} onChange={(e) => onChange({ fullPage: e.target.checked })} />
            <InfoTip text={t('settings.fullPageHint')} />{t('settings.fullPage')}
          </label>

          <Field id="appAccess" label={t('settings.access')} hint={t('settings.accessHint')}>
            <Select id="appAccess" value={app.access} onChange={(e) => onChange({ access: e.target.value })}>
              {ACCESS_KINDS.map(k => <option key={k} value={k}>{t(`access.${k}`)}</option>)}
            </Select>
          </Field>

          {app.access === 'Roles' && (
            <Field id="appRoles" label={t('settings.roles')} hint={t('settings.rolesHint')}>
              <div className="ad-roles">
                {app.roles.length > 0 && (
                  <div className="ad-role-chips">
                    {app.roles.map(name => (
                      <span key={name} className="ad-role-chip">
                        {name}
                        <button type="button" onClick={() => toggleRole(name)} aria-label={t('settings.removeRole', { role: name })} title={t('settings.removeRole', { role: name })}><Icon name="close" size={14} /></button>
                      </span>
                    ))}
                  </div>
                )}
                <Select id="appRoles" value="" onChange={(e) => { if (e.target.value) toggleRole(e.target.value) }} placeholder={roles === null ? t('settings.rolesLoading') : t('settings.addRole')} disabled={!roles?.some(name => !app.roles.includes(name))} aria-label={t('settings.addRole')}>
                  {(roles ?? []).filter(name => !app.roles.includes(name)).map(name => <option key={name} value={name}>{name}</option>)}
                </Select>
                {roles && roles.length === 0 && <p className="ad-note"><Icon name="info" size={16} /> {t('settings.noRoles')}</p>}
              </div>
            </Field>
          )}

          <Field id="appOrigins" label={t('settings.origins')} hint={t('settings.originsHint')}>
            <textarea id="appOrigins" className="form-input" rows={3} placeholder="https://intranet.example.com" value={app.allowedOrigins.join('\n')}
              onChange={(e) => onChange({ allowedOrigins: splitList(e.target.value) })} />
          </Field>

          <div className="form-group">
            <label><InfoTip text={t('settings.addressHint')} />{t('settings.address')}</label>
            {url ? (
              <div className="key-reveal-box ad-address">
                <code>{url}</code>
                <button type="button" className="key-copy-btn" data-tour="apps.copy-address" onClick={() => copy('url', url)}>
                  <Icon name={copied === 'url' ? 'check' : 'content_copy'} size={16} />
                  <span>{copied === 'url' ? t('common:actions.copied') : t('common:actions.copy')}</span>
                </button>
                <a className="key-copy-btn" href={url} target="_blank" rel="noopener noreferrer"><Icon name="open_in_new" size={16} /><span>{t('settings.open')}</span></a>
              </div>
            ) : <p className="ad-note"><Icon name="info" size={16} /> {t('settings.addressMissing')}</p>}
            {!published && <p className="ad-note"><Icon name="info" size={16} /> {t('settings.notPublished')}</p>}
            <div className="ad-address-actions">
              {url && (
                <button type="button" className="btn-cancel" data-tour="apps.copy-embed" onClick={() => copy('embed', embedFrame(url, app.name))}>
                  <Icon name={copied === 'embed' ? 'check' : 'code'} size={16} /> {copied === 'embed' ? t('common:actions.copied') : t('settings.embedCopy')}
                </button>
              )}
              <button type="button" className="btn-cancel" data-tour="apps.new-address" onClick={onRotate}><Icon name="autorenew" size={16} /> {t('settings.rotate')}</button>
            </div>
          </div>
        </div>

        <div className="modal-footer">
          <button type="button" className="btn-submit" onClick={onClose}>{t('common:actions.close')}</button>
        </div>
      </div>
    </div>
  )
}

SettingsPanel.propTypes = { app: PropTypes.object.isRequired, path: PropTypes.string, published: PropTypes.bool, onChange: PropTypes.func.isRequired, onRotate: PropTypes.func.isRequired, onClose: PropTypes.func.isRequired }

/** The address of the app, shown once after it was made or changed. */
function AddressDialog({ path, name, onClose }) {
  const { t } = useTranslation('apps')
  const url = appUrl(path)
  const [copied, setCopied] = useState('')

  const copy = async (what, text) => {
    try {
      await navigator.clipboard.writeText(text)
      setCopied(what)
    } catch {
      setCopied('')
    }
  }

  return (
    <div className="modal-overlay">
      <div className="form-modal key-reveal-modal" role="dialog" aria-modal="true" aria-label={t('address.title')}>
        <div className="form-modal-header"><h2>{t('address.title')}</h2></div>
        <div className="form-modal-body">
          <div className="key-reveal-warning"><Icon name="warning" size={18} /><span>{t('address.warning')}</span></div>
          <div className="form-group">
            <label>{t('address.url')}</label>
            <div className="key-reveal-box">
              <code>{url}</code>
              <button className="key-copy-btn" onClick={() => copy('url', url)}>
                <Icon name={copied === 'url' ? 'check' : 'content_copy'} size={16} />
                <span>{copied === 'url' ? t('common:actions.copied') : t('common:actions.copy')}</span>
              </button>
            </div>
          </div>
          <div className="form-group">
            <label><InfoTip text={t('address.embedHint')} />{t('address.embed')}</label>
            <div className="key-reveal-box">
              <code>{embedFrame(url, name)}</code>
              <button className="key-copy-btn" onClick={() => copy('embed', embedFrame(url, name))}>
                <Icon name={copied === 'embed' ? 'check' : 'content_copy'} size={16} />
                <span>{copied === 'embed' ? t('common:actions.copied') : t('common:actions.copy')}</span>
              </button>
            </div>
          </div>
        </div>
        <div className="form-modal-footer">
          <button className="btn-submit" onClick={onClose}>{t('address.done')}</button>
        </div>
      </div>
    </div>
  )
}

AddressDialog.propTypes = { path: PropTypes.string.isRequired, name: PropTypes.string, onClose: PropTypes.func.isRequired }

const fromDto = (dto) => ({
  name: dto.name ?? '',
  description: dto.description ?? '',
  access: dto.access ?? 'Public',
  roles: dto.roles ?? [],
  allowedOrigins: dto.allowedOrigins ?? [],
  isPublished: !!dto.isPublished,
  // Pages made before placement get their places here; they are saved with them.
  components: placeComponents(dto.definition?.components ?? []),
  fullPage: !!dto.definition?.fullPage,
})

// What a save keeps of an app, to tell whether it was changed elsewhere.
const appKey = (app) => JSON.stringify([app.name.trim(), app.description?.trim() ?? '', app.access, app.roles, app.allowedOrigins, app.isPublished, !!app.fullPage, cleanComponents(app.components)])

/** The page as it is saved. */
const definitionOf = (app) => ({ ...(app.fullPage ? { fullPage: true } : {}), components: cleanComponents(app.components) })

/** The designer of an app: components dropped on a grid of twelve columns, their settings in a panel on the right. */
export default function AppDesigner() {
  const { id } = useParams()
  const { t } = useTranslation('apps')
  const location = useLocation()
  const navigate = useNavigate()
  const [app, setApp] = useState(null)
  const [dirty, setDirty] = useState(false)
  // A short note in the header after a save, instead of a dialog that has to be closed.
  const [justSaved, setJustSaved] = useState(false)
  const [error, setError] = useState('')
  const [saving, setSaving] = useState(false)
  const [selected, setSelected] = useState(null)
  const [showSettings, setShowSettings] = useState(false)
  // The page the assistant proposed, until it is accepted or discarded in the conversation.
  const aiDraftRef = useRef(null)
  const aiFullPageRef = useRef(false)
  const [address, setAddress] = useState(location.state?.address ?? null)
  // The app as it was last read or saved, the version the assistant saved meanwhile, and the components that version changed.
  const savedKeyRef = useRef(null)
  const [changedDto, setChangedDto] = useState(null)
  const [fresh, setFresh] = useState(() => new Set())
  // A result the assistant showed, to add to the page once it is loaded.
  const pinRef = useRef(location.state?.pin ?? null)
  // The address and whether the saved app is published; the address answers only for the saved state.
  const [saved, setSaved] = useState({ path: location.state?.address ?? null, published: false })
  const [workflows, setWorkflows] = useState([])
  const [jobs, setJobs] = useState([])
  const targets = useMemo(() => ({ workflows, jobs }), [workflows, jobs])
  // Counts the saves, so that the forms read their fields again from the saved app.
  const [round, setRound] = useState(0)
  // The type being dragged in from the palette, for the size of its shadow on the grid.
  const [dragging, setDragging] = useState(null)
  const { modalProps, showConfirm, showError } = useModal()

  useEffect(() => {
    if (!justSaved) return undefined

    const timer = setTimeout(() => setJustSaved(false), 2500)

    return () => clearTimeout(timer)
  }, [justSaved])

  // The address is shown once; a reload of the page must not show it again.
  useEffect(() => {
    if (location.state?.address || location.state?.pin) navigate(location.pathname, { replace: true, state: null })
  }, [location.pathname, location.state, navigate])

  useEffect(() => {
    let active = true

    appService.getById(id)
      .then(r => {
        if (!active) return

        const dto = r?.data ?? r

        const loaded = fromDto(dto)
        savedKeyRef.current = appKey(loaded)
        const pin = pinRef.current
        pinRef.current = null

        // A result pinned from the assistant goes under the page, selected and not saved: the user looks at it and saves.
        if (pin) {
          const added = pinnedComponent(pin, loaded.components)
          loaded.components = placeComponents([...loaded.components, added])
          setSelected(added.id)
          setDirty(true)
        }

        setApp(loaded)
        setSaved(prev => ({ path: dto.path ?? prev.path, published: !!dto.isPublished }))
      })
      .catch(err => { if (active) setError(getApiErrorMessage(err, t('errors.load'))) })

    workflowService.getAll({ rowCount: 1000 })
      .then(r => { if (active) setWorkflows((r?.data?.data ?? r?.data ?? []).slice().sort((a, b) => (a.name ?? '').localeCompare(b.name ?? ''))) })
      .catch(() => { if (active) setWorkflows([]) })

    // Standalone jobs Fulow runs: jobs of workflow steps and jobs of other schedulers cannot be started from a page.
    jobService.getAll({ rowCount: 1000 })
      .then(r => { if (active) setJobs((r?.data?.data ?? r?.data ?? []).filter(j => !j.isExternal && !j.ownerWorkflowId).sort((a, b) => (a.displayName ?? '').localeCompare(b.displayName ?? ''))) })
      .catch(() => { if (active) setJobs([]) })

    return () => { active = false }
  }, [id, t])

  // Takes over the app as it is saved now, and marks for a moment what is new on the page.
  const takeOver = useCallback((dto) => {
    const next = fromDto(dto)
    const before = new Map((app?.components ?? []).map(c => [c.id, JSON.stringify(c)]))

    savedKeyRef.current = appKey(next)
    setChangedDto(null)
    setApp(next)
    setDirty(false)
    setSaved(prev => ({ path: dto.path ?? prev.path, published: !!dto.isPublished }))
    setRound(r => r + 1)
    setSelected(current => (next.components.some(c => c.id === current) ? current : null))
    setFresh(new Set(next.components.filter(c => before.get(c.id) !== JSON.stringify(c)).map(c => c.id)))
  }, [app])

  useEffect(() => {
    if (fresh.size === 0) return undefined

    document.querySelector('.ad-cell-live.is-fresh')?.scrollIntoView({ block: 'nearest', behavior: 'smooth' })
    const timer = setTimeout(() => setFresh(new Set()), 2500)

    return () => clearTimeout(timer)
  }, [fresh])

  // The assistant saved this app: the page shows it at once, unless that would throw away unsaved edits.
  useDataChanged(() => {
    if (!app || saving) return

    appService.getById(id)
      .then(r => {
        const dto = r?.data ?? r
        if (appKey(fromDto(dto)) === savedKeyRef.current) return
        if (dirty) setChangedDto(dto)
        else takeOver(dto)
      })
      .catch(() => { /* the page stays as it is */ })
  })

  const change = useCallback((patch) => {
    setApp(prev => ({ ...prev, ...patch }))
    setDirty(true)
  }, [])

  const setComponents = useCallback((next) => change({ components: typeof next === 'function' ? next(app.components) : next }), [app, change])

  // The designer attached to the assistant: it reads the page's components and proposes a page to it.
  useAssistantEditor({
    kind: 'app',
    label: app?.name?.trim() || t('designer.untitled'),
    getCurrent: () => (app?.components?.length > 0 ? JSON.stringify(definitionOf(app)) : ''),
    onDraft: (draft) => {
      const read = readAppDraft(draft, { components: app?.components ?? [], workflows, jobs, t: (key, values) => t(`aiDraft:${key}`, values), ta: t })
      aiDraftRef.current = read.components
      aiFullPageRef.current = read.fullPage

      return read
    },
    onAccept: () => {
      if (aiDraftRef.current) {
        setComponents(placeComponents(aiDraftRef.current))
        setApp(prev => ({ ...prev, fullPage: aiFullPageRef.current }))
      }
      aiDraftRef.current = null
      setSelected(null)
    },
    onDiscard: () => { aiDraftRef.current = null },
  })

  // The click that ends a drag lands on the card; it must not open the card's settings.
  const moving = useRef(false)
  const setMoving = useCallback((on) => {
    if (on) moving.current = true
    else setTimeout(() => { moving.current = false }, 0)
  }, [])

  const problems = useMemo(() => pageProblems(app?.components), [app])

  // The guided tour does not point at Save while a component is unfinished.
  useEffect(() => {
    setTourRequirements('apps', problems.map(p => `${p.id}: ${t(p.key)}`))
    return () => setTourRequirements('apps', [])
  }, [problems, t])

  /** The components with none on top of another; `activeId` keeps its place and the others make room. */
  const settleComponents = (list, activeId) => {
    const items = settle(list.map(c => ({ i: c.id, x: c.x, y: c.y, w: c.width, h: c.height })), new Map(list.map(c => [c.id, c.y])), activeId)
    const rows = new Map(items.map(item => [item.i, item.y]))

    return sortByPlace(list.map(c => (rows.get(c.id) === c.y ? c : { ...c, y: rows.get(c.id) })))
  }

  /** Adds a component: where it was dropped (with the others moved out of the way), or under the others. */
  const add = (type, at = null, layout = null) => {
    if (app.components.length >= MAX_COMPONENTS) return

    const component = newComponent(type, app.components, at && { x: at.x, y: at.y }, at && { width: at.w, height: at.h })
    const others = layout ? applyLayout(app.components, layout) : app.components

    setComponents(settleComponents([...others, component], component.id))
    setSelected(component.id)
  }

  /** Moves or resizes a component with the keyboard: the arrows move it, with Shift they change its size. */
  const keyMove = (event, c) => {
    if (event.target !== event.currentTarget) return

    if (event.key === 'Enter') return setSelected(c.id)
    if (event.key === 'Delete') {
      setComponents(removeComponent(app.components, c.id))
      if (selected === c.id) setSelected(null)
      return
    }

    const step = { ArrowRight: [1, 0], ArrowLeft: [-1, 0], ArrowDown: [0, 1], ArrowUp: [0, -1] }[event.key]
    if (!step) return

    event.preventDefault()

    const patch = event.shiftKey
      ? { width: clampWidth(Math.min(GRID_COLUMNS - c.x, c.width + step[0])), height: clampRows(c.height + step[1]) ?? 1 }
      : { x: Math.max(0, Math.min(GRID_COLUMNS - c.width, c.x + step[0])), y: Math.max(0, c.y + step[1]) }

    setComponents(settleComponents(updateComponent(app.components, c.id, patch), c.id))
  }

  // Publishing is a save that also turns the app on, and shows the address to share.
  const save = async (publish = false) => {
    const isPublished = app.isPublished || publish

    if (!app.name.trim()) return setError(t('form.nameRequired'))
    if (problems.length > 0) return setError(t('designer.fixProblems', { count: problems.length }))

    setSaving(true)
    setError('')

    try {
      await appService.update(id, {
        name: app.name.trim(),
        description: app.description?.trim() || null,
        definition: definitionOf(app),
        access: app.access,
        roles: app.access === 'Roles' ? app.roles : [],
        allowedOrigins: app.allowedOrigins,
        isPublished,
      })
      reportToTour(isPublished ? 'app published' : 'app saved')
      savedKeyRef.current = appKey({ ...app, isPublished })
      setChangedDto(null)
      setDirty(false)
      setSaved(prev => ({ ...prev, published: isPublished }))
      setRound(r => r + 1)
      setJustSaved(true)
      if (publish) {
        setApp(prev => ({ ...prev, isPublished: true }))
        if (saved.path) setAddress(saved.path)
      }
    } catch (err) {
      setError(getApiErrorMessage(err, t('errors.save')))
    } finally {
      setSaving(false)
    }
  }

  const rotate = async () => {
    const confirmed = await showConfirm(t('settings.rotateConfirm'), t('settings.rotate'), t('settings.rotate'), t('common:actions.cancel'))

    if (!confirmed) return

    try {
      const response = await appService.rotate(id)

      const path = (response?.data ?? response).path

      setShowSettings(false)
      setSaved(prev => ({ ...prev, path }))
      setAddress(path)
    } catch (err) {
      await showError(getApiErrorMessage(err, t('errors.save')))
    }
  }

  const [designSchemas, setDesignSchemas] = useState({})
  const designPage = useMemo(() => ({ definition: { components: app?.components ?? [] }, schemas: designSchemas }), [app?.components, designSchemas])

  // Forms read their fields from the saved app; a form added since shows them once the app is saved.
  useEffect(() => {
    let active = true

    wrap(appService.preview.describe(id)).then(({ ok, data }) => { if (active && ok) setDesignSchemas(data?.schemas ?? {}) })

    return () => { active = false }
  }, [id, round])

  const previewClient = useMemo(() => ({
    run: (componentId, input, action) => wrap(appService.preview.run(id, componentId, input, action)),
    result: (runId, componentId, action) => wrap(appService.preview.result(id, runId, componentId, action)),
    data: (componentId) => wrap(appService.preview.data(id, componentId)),
  }), [id])

  if (!app) {
    return (
      <div className="page role-list api-key-list app-designer">
        {error ? <div className="error">{error}</div> : <p className="ad-muted">{t('common:state.loading')}</p>}
      </div>
    )
  }

  const selectedComponent = app.components.find(c => c.id === selected)
  const problemOf = (cid) => problems.find(p => p.id === cid)

  const tools = (c) => {
    const problem = problemOf(c.id)

    return (
      <>
        <div className="ad-toolbar" role="presentation">
          <Icon name="drag_indicator" size={15} className="ad-grip" />
          <Icon name={typeInfo(c.type).icon} size={14} />
          <span className="ad-toolbar-type">{c.title ? c.id : t(`types.${c.type}`)}</span>
          {problem && <span className="ad-problem" title={t(problem.key)}><Icon name="warning" size={14} /></span>}
          <span className="ad-cell-size" title={t('designer.sizeHint')}>
            <Icon name="width" size={13} />{c.width}/{GRID_COLUMNS}
            <Icon name="height" size={13} />{c.height}{c.autoHeight ? '+' : ''}
          </span>
          <button type="button" className="ad-icon-btn ad-icon-btn--danger ad-nodrag" aria-label={t('designer.remove')} title={t('designer.remove')}
            onClick={(e) => { e.stopPropagation(); setComponents(removeComponent(app.components, c.id)); if (selected === c.id) setSelected(null) }}>
            <Icon name="delete" size={14} />
          </button>
        </div>
        {problem && <span className="ad-problem-line"><Icon name="warning" size={14} /> {t(problem.key)}</span>}
      </>
    )
  }

  // The canvas is the page itself, as visitors see it, laid out by the designer's grid with its tools on top.
  const design = {
    grid: (cells) => (
      <DesignGrid
        dragging={dragging}
        onMoving={setMoving}
        onChange={(layout) => setComponents(applyLayout(app.components, layout))}
        onDropNew={(layout, item) => { add(dragging, item, layout); setDragging(null) }}
        empty={app.components.length === 0 && (
          <div className="ad-empty">
            <Icon name="dashboard_customize" size={48} />
            <p>{t('designer.empty')}</p>
          </div>
        )}
        cells={cells.map(({ component: c, render }) => ({
          component: c,
          render: () => (
            <div className={'ad-cell-live' + (selected === c.id ? ' is-selected' : '') + (fresh.has(c.id) ? ' is-fresh' : '') + (problemOf(c.id) ? ' has-problem' : '')}
              role="button" tabIndex={0} aria-label={`${t(`types.${c.type}`)} ${c.title || c.id}`}
              onClick={() => { if (!moving.current) setSelected(c.id) }}
              onKeyDown={(e) => keyMove(e, c)}>
              {render(tools(c))}
            </div>
          ),
        }))} />
    ),
  }

  return (
    <div className="page role-list api-key-list app-designer">
      <Modal {...modalProps} />

      <header className="ad-header">
        <Link to="/apps" className="ad-back" aria-label={t('designer.back')}><Icon name="arrow_back" size={20} /></Link>
        <div className="ad-title">
          <h1>{app.name || t('designer.untitled')}</h1>
          <span className={'dtl-badge ' + (app.isPublished ? 'dtl-badge--success' : 'dtl-badge--muted')}>{app.isPublished ? t('list.published') : t('list.draft')}</span>
          {dirty && <span className="ad-unsaved">{t('designer.unsaved')}</span>}
          {!dirty && justSaved && <span className="ad-saved" role="status"><Icon name="check" size={14} /> {t('toast.saved')}</span>}
        </div>
        <div className="ad-actions">
          {saved.published && saved.path && (
            <a className="dtl-btn" data-tour="apps.open" href={appUrl(saved.path)} target="_blank" rel="noopener noreferrer" title={t('designer.openHint')}><Icon name="open_in_new" size={16} /> {t('designer.open')}</a>
          )}
          <button type="button" className="dtl-btn" data-tour="apps.settings" onClick={() => setShowSettings(true)}><Icon name="tune" size={16} /> {t('designer.settings')}</button>
          {/* A published app goes live with the save, so the button says so. */}
          {app?.isPublished ? (
            <button type="button" className="dtl-btn dtl-btn--primary" data-tour="apps.save" onClick={() => save()} disabled={saving} title={t('designer.deployHint')}>
              <Icon name="rocket_launch" size={16} /> {saving ? t('designer.deploying') : t('designer.deploy')}
            </button>
          ) : (
            <>
              <button type="button" className="dtl-btn" data-tour="apps.save" onClick={() => save()} disabled={saving}>
                <Icon name="save" size={16} /> {saving ? t('common:state.saving') : t('common:actions.save')}
              </button>
              <button type="button" className="dtl-btn dtl-btn--primary" data-tour="apps.publish" onClick={() => save(true)} disabled={saving} title={t('designer.publishHint', { access: t(`access.${app.access}`) })}>
                <Icon name="rocket_launch" size={16} /> {t('designer.publish')}
              </button>
            </>
          )}
        </div>
      </header>

      {error && <div className="form-error ad-error" role="alert"><Icon name="error" size={16} /><span>{error}</span></div>}
      {changedDto && <ChangedNotice onLoad={() => takeOver(changedDto)} onKeep={() => { savedKeyRef.current = appKey(fromDto(changedDto)); setChangedDto(null) }} />}

      <div className="ad-body">
        <aside className="ad-palette" aria-label={t('designer.palette')}>
          <h2>{t('designer.palette')}</h2>
          {COMPONENT_TYPES.map(({ type, icon }) => (
            <button key={type} type="button" className="ad-palette-item" data-tour="apps.add-component" draggable
              onDragStart={(e) => { e.dataTransfer.setData(NEW_TYPE, type); e.dataTransfer.setData('text/plain', ''); e.dataTransfer.effectAllowed = 'copy'; setDragging(type) }}
              onDragEnd={() => setDragging(null)}
              onClick={() => add(type)} title={t(`typeHints.${type}`)}>
              <Icon name={icon} size={18} />
              <span>{t(`types.${type}`)}</span>
            </button>
          ))}
          <p className="ad-muted ad-palette-hint">{t('designer.paletteHint')}</p>
        </aside>

        <div className="ad-canvas">
          <div className="ad-design">
            <AppView page={designPage} client={previewClient} design={design} />
          </div>
        </div>
      </div>

      {selectedComponent && (
        <ComponentPanel key={selectedComponent.id} component={selectedComponent} components={app.components} targets={targets} client={previewClient}
          onChange={(cid, patch) => setComponents(updateComponent(app.components, cid, patch))}
          onRemove={(cid) => { setComponents(removeComponent(app.components, cid)); setSelected(null) }}
          onClose={() => setSelected(null)} />
      )}

      {showSettings && <SettingsPanel app={app} path={saved.path} published={saved.published} onChange={change} onRotate={rotate} onClose={() => setShowSettings(false)} />}

      {address && <AddressDialog path={address} name={app.name} onClose={() => setAddress(null)} />}
    </div>
  )
}
