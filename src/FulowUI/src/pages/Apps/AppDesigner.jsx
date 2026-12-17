import { useCallback, useEffect, useMemo, useState } from 'react'
import PropTypes from 'prop-types'
import { Link, useLocation, useNavigate, useParams } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import appService from '../../services/appService'
import workflowService from '../../services/workflowService'
import roleService from '../../services/roleService'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import Select from '../../components/Select'
import Modal from '../../components/Modal'
import { useModal } from '../../hooks/useModal'
import { getApiErrorMessage } from '../../utils/errorUtils'
import AppView from './AppView'
import CodeEditor from '../../components/CodeEditor'
import {
  ACCESS_KINDS, CHART_TYPES, COMPONENT_TYPES, GRID_COLUMNS, MAX_COMPONENTS, SOURCE_KINDS, TEXT_VARIANTS,
  appUrl, clampWidth, cleanComponents, embedFrame, insertComponent, moveComponent, newComponent, pageProblems,
  removeComponent, splitList, startsRuns, typeInfo, updateComponent,
} from './appModel'
import { CODE_TEMPLATES, MAX_HEIGHT, MIN_HEIGHT, bridgeCompletions } from './codeFrame'
import CodePreview from './CodePreview'
// The address dialog and panels reuse the list pages' styles (scoped under .role-list and .api-key-list).
import '../UserManagement/RoleList.css'
import '../UserManagement/ApiKeyList.css'
import './AppDesigner.css'
import AppAiPanel from './AppAiPanel'

const NEW_TYPE = 'application/x-fulow-app-component'
const MOVE_INDEX = 'application/x-fulow-app-move'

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

function WorkflowSelect({ id, value, workflows, onChange }) {
  const { t } = useTranslation('apps')

  return (
    <Select id={id} value={value ?? ''} onChange={(e) => onChange(e.target.value || null)} placeholder={t('settings.chooseWorkflow')}>
      <option value="">{t('settings.chooseWorkflow')}</option>
      {workflows.map(w => <option key={w.id} value={w.id}>{w.name}</option>)}
    </Select>
  )
}

WorkflowSelect.propTypes = { id: PropTypes.string, value: PropTypes.string, workflows: PropTypes.array.isRequired, onChange: PropTypes.func.isRequired }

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
      {bad && <span className="ad-field-error">{t('settings.inputInvalid')}</span>}
    </>
  )
}

InputEditor.propTypes = { value: PropTypes.object, onChange: PropTypes.func.isRequired }

/** The settings of one component, in a panel on the right. */
/** The workflows code starts by name: fulow.run('name', input). */
function ActionsEditor({ actions, workflows, onChange }) {
  const { t } = useTranslation('apps')
  const list = actions ?? []
  const change = (index, patch) => onChange(list.map((a, i) => (i === index ? { ...a, ...patch } : a)))

  return (
    <div className="ad-actions">
      {list.map((a, i) => (
        <div key={i} className="ad-action">
          <input className="form-input ad-action-name" aria-label={t('settings.actionName')} placeholder={t('settings.actionName')} maxLength={40}
            value={a.name ?? ''} onChange={(e) => change(i, { name: e.target.value.replace(/\s/g, '') })} />
          <WorkflowSelect id={`appAction${i}`} value={a.workflowId} workflows={workflows} onChange={(workflowId) => change(i, { workflowId })} />
          <label className="ad-check ad-action-wait">
            <input type="checkbox" aria-label={t('settings.wait')} checked={a.waitForResult !== false} onChange={(e) => change(i, { waitForResult: e.target.checked ? undefined : false })} />
            {t('settings.actionWait')}
          </label>
          <button type="button" className="ad-icon-btn" aria-label={t('settings.removeAction')} title={t('settings.removeAction')} onClick={() => onChange(list.filter((_, j) => j !== i))}>
            <Icon name="close" size={14} />
          </button>
        </div>
      ))}
      <button type="button" className="btn-cancel ad-add-action" onClick={() => onChange([...list, { name: `action${list.length + 1}`, workflowId: null }])}>
        <Icon name="add" size={16} /> {t('settings.addAction')}
      </button>
    </div>
  )
}

ActionsEditor.propTypes = { actions: PropTypes.array, workflows: PropTypes.array.isRequired, onChange: PropTypes.func.isRequired }

function ComponentPanel({ component, components, workflows, client, onChange, onRemove, onClose }) {
  const { t } = useTranslation('apps')
  const c = component
  const set = (patch) => onChange(c.id, patch)
  const setSource = (patch) => set({ source: { ...c.source, ...patch } })
  const runners = components.filter(o => o.id !== c.id && startsRuns(o))
  const waits = c.type === 'form' || c.type === 'button'
  const codeWaits = c.type === 'code' && !!c.workflowId
  const sourced = c.type === 'table' || c.type === 'chart' || c.type === 'code'

  return (
    <div className="modal-overlay ad-overlay" onClick={(e) => { if (e.target === e.currentTarget) onClose() }}>
      <div className="modal-content mv-panel ad-panel" role="dialog" aria-label={t(`types.${c.type}`)}>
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
            <Field id="appWorkflow" label={t('settings.workflow')} hint={t(`settings.workflowHint.${c.type}`)}>
              <WorkflowSelect id="appWorkflow" value={c.workflowId} workflows={workflows} onChange={(workflowId) => set({ workflowId })} />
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
              <label className="ad-check">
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
                <Field id="appSourceWorkflow" label={t('settings.workflow')}>
                  <WorkflowSelect id="appSourceWorkflow" value={c.source.workflowId} workflows={workflows} onChange={(workflowId) => setSource({ workflowId })} />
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
              <ActionsEditor actions={c.actions} workflows={workflows} onChange={(actions) => set({ actions })} />
            </Field>
          )}

          {c.type === 'code' && (
            <Field id="appHeight" label={t('settings.height')} hint={t('settings.heightHint', { min: MIN_HEIGHT, max: MAX_HEIGHT })}>
              <input id="appHeight" type="number" min={MIN_HEIGHT} max={MAX_HEIGHT} className="form-input" value={c.height ?? ''} placeholder={t('settings.heightAuto')}
                onChange={(e) => set({ height: e.target.value === '' ? null : Number(e.target.value) })} />
            </Field>
          )}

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
  workflows: PropTypes.array.isRequired,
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
      <div className="modal-content mv-panel ad-panel" role="dialog" aria-label={t('settings.appTitle')}>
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

          <label className="ad-check">
            <input type="checkbox" aria-label={t('settings.published')} checked={app.isPublished} onChange={(e) => onChange({ isPublished: e.target.checked })} />
            <InfoTip text={t('settings.publishedHint')} />{t('settings.published')}
          </label>

          <Field id="appAccess" label={t('settings.access')} hint={t('settings.accessHint')}>
            <Select id="appAccess" value={app.access} onChange={(e) => onChange({ access: e.target.value })}>
              {ACCESS_KINDS.map(k => <option key={k} value={k}>{t(`access.${k}`)}</option>)}
            </Select>
          </Field>

          {app.access === 'Roles' && (
            <Field id="appRoles" label={t('settings.roles')} hint={t('settings.rolesHint')}>
              {roles && roles.length > 0 ? (
                <div className="ad-roles">
                  {roles.map(name => (
                    <label key={name} className="ad-check">
                      <input type="checkbox" checked={app.roles.includes(name)} onChange={() => toggleRole(name)} /> {name}
                    </label>
                  ))}
                </div>
              ) : (
                <textarea id="appRoles" className="form-input" rows={3} value={app.roles.join('\n')} onChange={(e) => onChange({ roles: splitList(e.target.value) })} />
              )}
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
                <button type="button" className="key-copy-btn" onClick={() => copy('url', url)}>
                  <Icon name={copied === 'url' ? 'check' : 'content_copy'} size={16} />
                  <span>{copied === 'url' ? t('common:actions.copied') : t('common:actions.copy')}</span>
                </button>
                <a className="key-copy-btn" href={url} target="_blank" rel="noopener noreferrer"><Icon name="open_in_new" size={16} /><span>{t('settings.open')}</span></a>
              </div>
            ) : <p className="ad-note"><Icon name="info" size={16} /> {t('settings.addressMissing')}</p>}
            {!published && <p className="ad-note"><Icon name="info" size={16} /> {t('settings.notPublished')}</p>}
            <div className="ad-address-actions">
              {url && (
                <button type="button" className="btn-cancel" onClick={() => copy('embed', embedFrame(url, app.name))}>
                  <Icon name={copied === 'embed' ? 'check' : 'code'} size={16} /> {copied === 'embed' ? t('common:actions.copied') : t('settings.embedCopy')}
                </button>
              )}
              <button type="button" className="btn-cancel" onClick={onRotate}><Icon name="autorenew" size={16} /> {t('settings.rotate')}</button>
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
      <div className="form-modal key-reveal-modal">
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
  components: dto.definition?.components ?? [],
})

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
  const [mode, setMode] = useState('design')
  const [selected, setSelected] = useState(null)
  const [showSettings, setShowSettings] = useState(false)
  const [showAi, setShowAi] = useState(false)
  const [address, setAddress] = useState(location.state?.address ?? null)
  // The address and whether the saved app is published; the address answers only for the saved state.
  const [saved, setSaved] = useState({ path: location.state?.address ?? null, published: false })
  const [workflows, setWorkflows] = useState([])
  const [preview, setPreview] = useState({ page: null, error: '', round: 0 })
  const [dropAt, setDropAt] = useState(null)
  const { modalProps, showConfirm, showError } = useModal()

  useEffect(() => {
    if (!justSaved) return undefined

    const timer = setTimeout(() => setJustSaved(false), 2500)

    return () => clearTimeout(timer)
  }, [justSaved])

  // The address is shown once; a reload of the page must not show it again.
  useEffect(() => {
    if (location.state?.address) navigate(location.pathname, { replace: true, state: null })
  }, [location.pathname, location.state, navigate])

  useEffect(() => {
    let active = true

    appService.getById(id)
      .then(r => {
        if (!active) return

        const dto = r?.data ?? r

        setApp(fromDto(dto))
        setSaved(prev => ({ path: dto.path ?? prev.path, published: !!dto.isPublished }))
      })
      .catch(err => { if (active) setError(getApiErrorMessage(err, t('errors.load'))) })

    workflowService.getAll({ rowCount: 1000 })
      .then(r => { if (active) setWorkflows((r?.data?.data ?? r?.data ?? []).slice().sort((a, b) => (a.name ?? '').localeCompare(b.name ?? ''))) })
      .catch(() => { if (active) setWorkflows([]) })

    return () => { active = false }
  }, [id, t])

  const change = useCallback((patch) => {
    setApp(prev => ({ ...prev, ...patch }))
    setDirty(true)
  }, [])

  const setComponents = useCallback((next) => change({ components: typeof next === 'function' ? next(app.components) : next }), [app, change])

  const problems = useMemo(() => pageProblems(app?.components), [app])

  const add = (type, index) => {
    if (app.components.length >= MAX_COMPONENTS) return

    const component = newComponent(type, app.components)

    setComponents(insertComponent(app.components, component, index))
    setSelected(component.id)
  }

  const onDrop = (event, index) => {
    event.preventDefault()
    setDropAt(null)

    const type = event.dataTransfer.getData(NEW_TYPE)
    const from = event.dataTransfer.getData(MOVE_INDEX)

    if (type) return add(type, index)
    if (from !== '') {
      const fromIndex = Number(from)

      setComponents(moveComponent(app.components, fromIndex, fromIndex < index ? index - 1 : index))
    }
  }

  const save = async () => {
    if (!app.name.trim()) return setError(t('form.nameRequired'))
    if (problems.length > 0) return setError(t('designer.fixProblems', { count: problems.length }))

    setSaving(true)
    setError('')

    try {
      await appService.update(id, {
        name: app.name.trim(),
        description: app.description?.trim() || null,
        definition: { components: cleanComponents(app.components) },
        access: app.access,
        roles: app.access === 'Roles' ? app.roles : [],
        allowedOrigins: app.allowedOrigins,
        isPublished: app.isPublished,
      })
      setDirty(false)
      setSaved(prev => ({ ...prev, published: app.isPublished }))
      setPreview(p => ({ ...p, round: p.round + 1 }))
      setJustSaved(true)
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

  const previewClient = useMemo(() => ({
    run: (componentId, input, action) => wrap(appService.preview.run(id, componentId, input, action)),
    result: (runId, componentId, action) => wrap(appService.preview.result(id, runId, componentId, action)),
    data: (componentId) => wrap(appService.preview.data(id, componentId)),
  }), [id])

  useEffect(() => {
    if (mode !== 'preview') return undefined

    let active = true

    wrap(appService.preview.describe(id)).then(({ ok, data }) => {
      if (!active) return

      setPreview(p => ({ ...p, page: ok ? data : null, error: ok ? '' : (data?.error || t('errors.preview')) }))
    })

    return () => { active = false }
  }, [mode, id, preview.round, t])

  if (!app) {
    return (
      <div className="page role-list api-key-list app-designer">
        {error ? <div className="error">{error}</div> : <p className="ad-muted">{t('common:state.loading')}</p>}
      </div>
    )
  }

  const selectedComponent = app.components.find(c => c.id === selected)
  const problemOf = (cid) => problems.find(p => p.id === cid)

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
          <div className="ad-mode" role="tablist">
            <button type="button" role="tab" aria-selected={mode === 'design'} className={mode === 'design' ? 'is-active' : ''} onClick={() => setMode('design')}>
              <Icon name="edit" size={16} /> {t('designer.design')}
            </button>
            <button type="button" role="tab" aria-selected={mode === 'preview'} className={mode === 'preview' ? 'is-active' : ''} onClick={() => setMode('preview')}>
              <Icon name="visibility" size={16} /> {t('designer.preview')}
            </button>
          </div>
          <button type="button" className="dtl-btn" onClick={() => { setSelected(null); setShowAi(true) }} title={t('aiDraft:appTitle')}><Icon name="auto_awesome" size={16} /> {t('aiDraft:toolbar')}</button>
          {saved.published && saved.path && (
            <a className="dtl-btn" href={appUrl(saved.path)} target="_blank" rel="noopener noreferrer" title={t('designer.openHint')}><Icon name="open_in_new" size={16} /> {t('designer.open')}</a>
          )}
          <button type="button" className="dtl-btn" onClick={() => setShowSettings(true)}><Icon name="tune" size={16} /> {t('designer.settings')}</button>
          <button type="button" className="dtl-btn dtl-btn--primary" onClick={save} disabled={saving}>
            <Icon name="save" size={16} /> {saving ? t('common:state.saving') : t('common:actions.save')}
          </button>
        </div>
      </header>

      {error && <div className="form-error ad-error" role="alert"><Icon name="error" size={16} /><span>{error}</span></div>}

      {mode === 'preview' ? (
        <div className="ad-preview">
          {dirty && <p className="ad-note"><Icon name="info" size={16} /> {t('designer.previewSaved')}</p>}
          {preview.error && <div className="error">{preview.error}</div>}
          {preview.page && <AppView key={preview.round} page={preview.page} client={previewClient} />}
        </div>
      ) : (
        <div className="ad-body">
          <aside className="ad-palette" aria-label={t('designer.palette')}>
            <h2>{t('designer.palette')}</h2>
            {COMPONENT_TYPES.map(({ type, icon }) => (
              <button key={type} type="button" className="ad-palette-item" draggable
                onDragStart={(e) => { e.dataTransfer.setData(NEW_TYPE, type); e.dataTransfer.effectAllowed = 'copy' }}
                onClick={() => add(type)} title={t(`typeHints.${type}`)}>
                <Icon name={icon} size={18} />
                <span>{t(`types.${type}`)}</span>
              </button>
            ))}
            <p className="ad-muted ad-palette-hint">{t('designer.paletteHint')}</p>
          </aside>

          <div className="ad-canvas" onDragOver={(e) => { e.preventDefault(); setDropAt(app.components.length) }} onDrop={(e) => onDrop(e, app.components.length)}
            onDragLeave={(e) => { if (e.currentTarget === e.target) setDropAt(null) }}>
            {app.components.length === 0 ? (
              <div className="ad-empty">
                <Icon name="dashboard_customize" size={48} />
                <p>{t('designer.empty')}</p>
              </div>
            ) : (
              <div className="ad-grid">
                {app.components.map((c, index) => {
                  const problem = problemOf(c.id)

                  return (
                    <div key={c.id}
                      className={'ad-cell' + (selected === c.id ? ' is-selected' : '') + (problem ? ' has-problem' : '') + (dropAt === index ? ' is-drop-target' : '')}
                      style={{ '--av-span': c.width }} draggable
                      onDragStart={(e) => { e.dataTransfer.setData(MOVE_INDEX, String(index)); e.dataTransfer.effectAllowed = 'move' }}
                      onDragOver={(e) => { e.preventDefault(); e.stopPropagation(); setDropAt(index) }}
                      onDrop={(e) => { e.stopPropagation(); onDrop(e, index) }}
                      onClick={() => setSelected(c.id)}
                      onKeyDown={(e) => { if (e.key === 'Enter') setSelected(c.id) }}
                      role="button" tabIndex={0} aria-label={`${t(`types.${c.type}`)} ${c.title || c.id}`}>
                      <div className="ad-cell-head">
                        <Icon name="drag_indicator" size={16} className="ad-grip" />
                        <Icon name={typeInfo(c.type).icon} size={16} />
                        <span className="ad-cell-type">{t(`types.${c.type}`)}</span>
                        <span className="ad-cell-width">{c.width}/{GRID_COLUMNS}</span>
                        <button type="button" className="ad-icon-btn" aria-label={t('designer.narrower')} title={t('designer.narrower')}
                          onClick={(e) => { e.stopPropagation(); setComponents(updateComponent(app.components, c.id, { width: clampWidth(c.width - 1) })) }}>
                          <Icon name="remove" size={14} />
                        </button>
                        <button type="button" className="ad-icon-btn" aria-label={t('designer.wider')} title={t('designer.wider')}
                          onClick={(e) => { e.stopPropagation(); setComponents(updateComponent(app.components, c.id, { width: clampWidth(c.width + 1) })) }}>
                          <Icon name="add" size={14} />
                        </button>
                      </div>
                      <div className="ad-cell-body">
                        <strong>{c.title || (c.type === 'text' ? (c.text || '').slice(0, 80) : c.id)}</strong>
                        {c.workflowId && <span className="ad-muted">{workflows.find(w => w.id === c.workflowId)?.name ?? c.workflowId}</span>}
                        {problem && <span className="ad-problem"><Icon name="warning" size={14} /> {t(problem.key)}</span>}
                      </div>
                    </div>
                  )
                })}
                <div className={'ad-end' + (dropAt === app.components.length ? ' is-drop-target' : '')} />
              </div>
            )}
          </div>
        </div>
      )}

      {selectedComponent && mode === 'design' && (
        <ComponentPanel key={selectedComponent.id} component={selectedComponent} components={app.components} workflows={workflows} client={previewClient}
          onChange={(cid, patch) => setComponents(updateComponent(app.components, cid, patch))}
          onRemove={(cid) => { setComponents(removeComponent(app.components, cid)); setSelected(null) }}
          onClose={() => setSelected(null)} />
      )}

      {showAi && (
        <AppAiPanel components={app.components} workflows={workflows}
          onAccept={(next) => { setComponents(next); setSelected(null); setMode('design'); setShowAi(false) }}
          onClose={() => setShowAi(false)} />
      )}

      {showSettings && <SettingsPanel app={app} path={saved.path} published={saved.published} onChange={change} onRotate={rotate} onClose={() => setShowSettings(false)} />}

      {address && <AddressDialog path={address} name={app.name} onClose={() => setAddress(null)} />}
    </div>
  )
}
