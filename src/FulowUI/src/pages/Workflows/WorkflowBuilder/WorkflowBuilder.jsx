import { useState, useEffect, useCallback, useMemo, useRef } from 'react'
import { createPortal, flushSync } from 'react-dom'
import { useParams, useNavigate, useLocation, Link } from 'react-router-dom'
import { Trans, useTranslation } from 'react-i18next'
import {
  ReactFlow,
  Background,
  Controls,
  MiniMap,
  applyNodeChanges,
  MarkerType,
  Panel,
  useReactFlow,
  ReactFlowProvider,
} from '@xyflow/react'
import '@xyflow/react/dist/style.css'
import workflowService from '../../../services/workflowService'
import jobService from '../../../services/jobService'
import workerService from '../../../services/workerService'
import Icon from '../../../components/Icon'
import Modal from '../../../components/Modal'
import { useModal } from '../../../hooks/useModal'
import { COMMANDS, registerCommand } from '../../../utils/appCommands'
import useUnsavedChanges from '../../../hooks/useUnsavedChanges'
import CronExpressionInput from '../../../components/CronExpressionInput'
import TimeZonePicker from '../../../components/TimeZonePicker'
import WorkflowDiffView from '../WorkflowDiffView'
import { isEmptyDiff } from '../workflowDiff'
import { parseSchemaFields } from '../schemaFields'
import { parseSchema } from './inputSchema'
import FlowNode, { BoxFlowNode } from './FlowNode'
import NoteNode from './NoteNode'
import InputSchemaEditor from './InputSchemaEditor'
import { NOTE_HEIGHT, NOTE_WIDTH, miniMapColor, newNoteId, noteNodes, withNote } from './notes'
import CustomEdge from './CustomEdge'
import StepConfigPanel from './StepConfigPanel'
import EdgeConfigPanel from './EdgeConfigPanel'
import NodePalette from './NodePalette'
import { ADD_STEP_EVENT, ADD_TRIGGER_EVENT, DOCK_CLAIM_EVENT, NODE_DRAG_TYPE, RUN_STARTED_EVENT, SHOW_PROBLEM_EVENT } from './nodeDrag'
import TestInputDialog from './TestInputDialog'
import { nodeCatalog } from './nodeCatalog'
import { Switch } from '../../../components/JobDataForm/fields'
import '../../../components/JobDataForm/JobDataForm.css'
import usePresence from '../../../hooks/usePresence'
import CanvasContextMenu from './CanvasContextMenu'
import { inlineConfig, inlineFromJob, isInlineTask } from './inlineTasks'
import { appStepFields, isAppTypeId } from './connectorSteps'
import { knownAppTypes, loadAppTypes } from './useAppTypes'
import useHistory from './useHistory'
import useSampleRun from './useSampleRun'
import { keepNodeState } from './flowNodes'
import useMeasuredHandles from './useMeasuredHandles'
import { NODE_WIDTH, NODE_HEIGHT, H_GAP, V_GAP } from './autoLayout'
import { BOX_PADDING, absolutePosition, arrangeSteps, boxAt, boxSize, copySteps, moveToBox, newBodyId, parentsFirst, pasteSteps, wrapInTryCatch } from './bodies'
import { pinsForTest, readPins, renamePin, withPin, writePins } from './pins'
import YamlView from './YamlView'
import { readWorkflowDraft } from './workflowAiDraft'
import { docToYaml } from './workflowYaml'
import useAssistantEditor from '../../../hooks/useAssistantEditor'
import {
  docFromApi,
  toPayload,
  findSaveError,
  findSaveErrors,
  connectionProblem,
  cardHeight,
  defaultConfig,
  drawnPort,
  drawnPorts,
  drawnTarget,
  storedPort,
  makeKey,
  nextOrder,
  isTempId,
  remapStepIds,
  withKey,
  withStep,
  without,
  canBeDisabled,
  holdsSteps,
  BODY_ORIGIN,
  NODE_TYPE,
} from './workflowDoc'
import { Skeleton } from '../../../components/Skeleton'
import './WorkflowBuilder.css'
import Select from '../../../components/Select'
import InfoTip from '../../../components/InfoTip'
import { reportToTour, setTourRequirements } from '../../../utils/tour'
import useDataChanged from '../../../hooks/useDataChanged'
import ChangedNotice from '../../../components/ChangedNotice'

const nodeTypes = { flow: FlowNode, box: BoxFlowNode, note: NoteNode }
const edgeTypes = { custom: CustomEdge }

// Values of FailureStrategy, with the key of their label under settings.failureStrategies.
const failureStrategies = [
  { value: 0, key: 'stop' },
  { value: 1, key: 'continue' },
]

const defaultEdgeOptions = {
  markerEnd: { type: MarkerType.ArrowClosed, color: '#646cff' },
  style: { stroke: '#646cff', strokeWidth: 2 },
  animated: true,
}

const emptyDoc = {
  form: {
    name: '',
    description: '',
    tags: [],
    isActive: true,
    failureStrategy: 0,
    maxStepRetries: 0,
    maxRetryAfter: 10,
    timeoutSeconds: '',
    cronExpression: '',
    timeZoneId: 'UTC',
    overlapPolicy: 0,
    maxConcurrentRuns: '',
    concurrencyKey: '',
    concurrencyGroup: '',
    deadlineSeconds: '',
    scheduleInputText: '',
    exposeAsTool: false,
  },
  steps: [],
  edges: [],
  schemaText: '',
  notes: [],
}

const noSelection = { nodes: [], edges: [] }

// Run statuses: Completed, Failed, Cancelled, PartiallyCompleted.
const FINISHED_RUN = new Set([2, 3, 4, 5])
const TEST_OUTCOME = { 2: 'completed', 3: 'failed', 4: 'cancelled', 5: 'partial' }

// Typing in one of these is one undo step per pause rather than one per letter.
const typedStepFields = new Set(['stepName', 'delaySeconds', 'inputText', 'config', 'policy', 'rateLimits'])

// Text boxes with their own content, where Ctrl+Z belongs to the box and not to the workflow.
const ownUndo = '.wfb-palette, .wfb-tag-input, .wfb-draft, .wfb-rule, .mv-jobselect-menu, .mv-select-panel, .wfb-yaml'

let _tempIdSeq = 1
const newTempId = () => `step-${_tempIdSeq++}`

/** The nearest place at or below `wanted` where a new node covers no other. */
function freePosition(steps, wanted) {
  let y = wanted.y

  const taken = () => steps.some(s =>
    Math.abs(s.positionX - wanted.x) < NODE_WIDTH + 20 && Math.abs(s.positionY - y) < NODE_HEIGHT + 20)

  while (taken()) y += NODE_HEIGHT + V_GAP

  return { positionX: Math.round(wanted.x), positionY: Math.round(y) }
}

let _edgeSeq = 1
const newEdge = (edges, { source, target, sourceHandle, targetHandle }) => ({
  id: `e-${source}-${target}-new${_edgeSeq++}`,
  source,
  target,
  sourceHandle: sourceHandle || null,
  targetHandle: targetHandle || null,
  label: '',
  order: nextOrder(edges),
  edgeConfigJson: null,
})

const docKey = (doc) => JSON.stringify(doc)

// What was copied, kept while the editor is open, so it can be pasted in another workflow too.
let _clipboard = null

/** Adds or removes the ids named by React Flow's selection changes. */
function applySelection(current, changes) {
  const next = new Set(current)

  for (const change of changes) {
    if (change.type !== 'select') continue

    if (change.selected) next.add(change.id)
    else next.delete(change.id)
  }

  return [...next]
}

// ─── Inner component (needs useReactFlow hook) ───────────────────────────────
/**
 * `toolbarSlot`: in the workspace, the element of its title row the builder's actions go into.
 * `canvasTop`: in the workspace, shown at the top of the canvas (its mode tabs).
 */
function WorkflowBuilderInner({ embedded = false, onProblemsChange = null, runOverlay = null, toolbarSlot = null, canvasTop = null }) {
  const { t } = useTranslation('builder')
  const { t: tx } = useTranslation('executionControl')
  const { id } = useParams()
  const navigate = useNavigate()
  const location = useLocation()
  const isEdit = !!id
  const { modalProps, showSuccess, showError, showConfirm, showWarning } = useModal()
  const { fitView, screenToFlowPosition, setCenter, getZoom } = useReactFlow()

  const [jobs, setJobs] = useState([])
  const [workers, setWorkers] = useState([])
  const [loading, setLoading] = useState(isEdit)
  const [saving, setSaving] = useState(false)
  const [selection, setSelection] = useState(noSelection)
  const [showSettings, setShowSettings] = useState(false)
  const nameInputRef = useRef(null)
  // A saved draft: steps, edges, schema and notes that new runs do not use yet.
  const [hasDraft, setHasDraft] = useState(false)
  const [publishedVersion, setPublishedVersion] = useState(null)
  const [editingNote, setEditingNote] = useState(null)

  // A test run from the editor: { stepKey, runId, status: starting | running | done, runStatus }.
  const [test, setTest] = useState(null)
  // A test that waits for its run input: { stepKey }.
  const [testAsk, setTestAsk] = useState(null)
  // A test asked for on a new workflow, started once it is created and opened again.
  const pendingTestRef = useRef(null)

  // Open palette: where it is, and the output the new step should be connected to, if any.
  const [palette, setPalette] = useState(null)
  const addButtonRef = useRef(null)
  const canvasRef = useRef(null)
  const [tagInput, setTagInput] = useState('')
  const [notice, setNotice] = useState(null)
  const [clipboard, setClipboardState] = useState(() => _clipboard)
  const setClipboard = (clip) => { _clipboard = clip; setClipboardState(clip) }
  // The canvas, or the workflow as YAML.
  const [view, setView] = useState('canvas')
  // Applies the YAML text at once while the YAML view is open (see YamlView).
  const yamlFlushRef = useRef(null)
  // A box a dragged step would go into, drawn as a drop target.
  const [dropBox, setDropBox] = useState(null)
  // The AI panel: null, { fix: null } to draft, or { fix: { occurrenceId, stepKey } } to fix a failed step.
  // An AI draft shown on the canvas until it is accepted or dropped: { doc, diff, canvas }.
  const [aiDraft, setAiDraft] = useState(null)
  // Open right-click menu: where it is and what it is about.
  const [menu, setMenu] = useState(null)
  const reconnectingRef = useRef(null)

  // The whole workflow being edited. Every change to it goes through `commit`, which is what
  // makes it undoable.
  const { value: doc, commit, undo, redo, reset, mapAll, canUndo, canRedo } = useHistory(emptyDoc)
  const { form, steps, edges, schemaText, notes } = doc
  // While an AI draft is shown the canvas draws it, with the steps and connections it removes, and cannot be edited.
  const shownSteps = aiDraft?.canvas.steps ?? steps
  const shownEdges = aiDraft?.canvas.edges ?? edges

  const [savedKey, setSavedKey] = useState(() => docKey(emptyDoc))
  const isDirty = useMemo(() => docKey(doc) !== savedKey, [doc, savedKey])

  useUnsavedChanges(isDirty && !loading, () => showConfirm(
    t('leave.message'),
    t('leave.title'),
    t('leave.leave'),
    t('leave.stay')
  ))

  // A short message over the canvas, for a refused connection.
  useEffect(() => {
    if (!notice) return

    const timer = setTimeout(() => setNotice(null), 5000)

    return () => clearTimeout(timer)
  }, [notice])

  const jobsMap = useMemo(() => Object.fromEntries(jobs.map(j => [j.id, j])), [jobs])

  // Outputs pinned for test runs, kept in this browser per workflow.
  const [pins, setPinsState] = useState(() => readPins(id))
  useEffect(() => { setPinsState(readPins(id)) }, [id])
  const setPin = useCallback((stepKey, value) => setPinsState(current => {
    const next = withPin(current, stepKey, value)

    writePins(id, next)
    return next
  }), [id])

  // jobNameInWorker → { resultFields, dataFields } — worker schema'larından oluşturulur
  const schemasMap = useMemo(() => {
    const map = {}
    for (const worker of workers) {
      for (const jobName of (worker.jobNames || [])) {
        const dataSchemaJson = worker.jobDataDefinitions?.[jobName]
        const resultSchemaJson = worker.jobResultDefinitions?.[jobName]
        map[jobName] = {
          dataFields: parseSchemaFields(dataSchemaJson),
          resultFields: parseSchemaFields(resultSchemaJson),
        }
      }
    }
    return map
  }, [workers])

  // ── Edits ───────────────────────────────────────────────────────────────────
  const setField = (field, value, typed = false) =>
    commit(d => ({ ...d, form: { ...d.form, [field]: value } }), typed ? `form:${field}` : null)

  const selectStep = useCallback((tempId) => setSelection({ nodes: [tempId], edges: [] }), [])
  const selectEdge = useCallback((edgeId) => setSelection({ nodes: [], edges: [edgeId] }), [])
  // A connection opened from a step's panel goes back to that step; one picked on the canvas does not.
  const [edgeBackTo, setEdgeBackTo] = useState(null)
  useEffect(() => { if (selection.edges.length === 0) setEdgeBackTo(null) }, [selection])
  const clearSelection = useCallback(() => setSelection(noSelection), [])

  const handleDeleteStep = useCallback((tempId) => commit(d => without(d, [tempId], [])), [commit])
  const handleDeleteEdge = useCallback((edgeId) => commit(d => without(d, [], [edgeId])), [commit])

  // Turns the steps off, or back on when all of them are off.
  const toggleDisabled = (ids) => commit(d => {
    const targets = d.steps.filter(s => ids.includes(s.tempId) && canBeDisabled(s))
    const off = targets.length > 0 && targets.every(s => s.disabled)

    return { ...d, steps: d.steps.map(s => targets.includes(s) ? { ...s, disabled: !off } : s) }
  })

  const updateStep = (updated) => {
    const current = steps.find(s => s.tempId === updated.tempId)
    const changed = current ? Object.keys(updated).filter(key => updated[key] !== current[key]) : []
    const typed = changed.length === 1 && typedStepFields.has(changed[0])

    commit(d => withStep(d, updated), typed ? `step:${updated.tempId}:${changed[0]}` : null)
  }

  const renameKey = (tempId, key) => {
    const before = steps.find(s => s.tempId === tempId)?.key

    if (before && id) setPinsState(current => {
      const next = renamePin(current, before, key)

      writePins(id, next)
      return next
    })

    renameKeyInDoc(tempId, key)
  }

  const renameKeyInDoc = (tempId, key) => commit(d => {
    const renamed = withKey(d, tempId, key)

    return { ...renamed, steps: renamed.steps.map(s => s.tempId === tempId ? { ...s, keyAuto: undefined } : s) }
  })

  const updateEdge = (updated) => {
    const current = edges.find(e => e.id === updated.id)
    const moved = current && (current.source !== updated.source || current.target !== updated.target || current.sourceHandle !== updated.sourceHandle)
    const problem = moved ? connectionProblem(edges, updated, updated.id, steps) : null

    if (problem) { setNotice(problem); return }

    commit(d => ({ ...d, edges: d.edges.map(e => e.id === updated.id ? updated : e) }), moved ? null : `edge:${updated.id}`)
  }

  // ── Notes ───────────────────────────────────────────────────────────────────
  const handleNoteText = useCallback((noteId, text) => commit(d => withNote(d, noteId, { text }), `note:${noteId}`), [commit])
  const handleNoteEditEnd = useCallback(() => setEditingNote(null), [])

  const handleNoteResize = useCallback((noteId, width, height) =>
    commit(d => withNote(d, noteId, { width: Math.round(width), height: Math.round(height) })), [commit])

  // At a point on the canvas, or in the middle of what is in view.
  const addNote = (at = null) => {
    const rect = canvasRef.current.getBoundingClientRect()
    const center = at ?? screenToFlowPosition({ x: rect.left + rect.width / 2, y: rect.top + rect.height / 2 })
    const noteId = newNoteId()

    commit(d => ({
      ...d,
      notes: [...d.notes, {
        id: noteId,
        value: {
          text: '',
          x: Math.round(center.x - NOTE_WIDTH / 2),
          y: Math.round(center.y - NOTE_HEIGHT / 2),
          width: NOTE_WIDTH,
          height: NOTE_HEIGHT,
        },
      }],
    }))
    selectStep(noteId)
    setEditingNote(noteId)
  }

  // ── Palette ─────────────────────────────────────────────────────────────────
  const closePalette = useCallback(() => setPalette(null), [])
  // The panel stays mounted after it closes, until its slide-out ends.
  const [paletteMounted, setPaletteMounted] = useState(false)
  if (palette && !paletteMounted) setPaletteMounted(true)
  const unmountPalette = useCallback(() => setPaletteMounted(false), [])

  const togglePalette = () => {
    const rect = addButtonRef.current?.getBoundingClientRect()

    setPalette(current => current ? null : { anchor: { left: rect?.left ?? 8, top: (rect?.bottom ?? 0) + 6 }, from: null })
  }

  const handleAddNext = useCallback((stepId, handleId, anchor) => setPalette({ anchor, from: { stepId, handleId } }), [])

  // The hover toolbar of a node. Its handler is set further down, where the menu and copies are defined.
  const nodeActionRef = useRef(null)
  const handleNodeAction = useCallback((action, stepId, event) => nodeActionRef.current?.(action, stepId, event), [])

  /**
   * Adds a step of a type. `dropAt` is a point on the canvas (in flow coordinates) the step was dropped
   * on from the workspace's palette; otherwise the open palette says where (after a port, or at a point),
   * or it goes in the middle of what is in view.
   */
  // A worker that offers the job type, preferring one that is online; '' leaves the choice to the user.
  const workerOffering = (jobType) => {
    const offering = workers.filter(w => !w.metadata?.isExternal && (w.jobNames || []).includes(jobType))

    return (offering.find(w => /active|online/i.test(String(w.status ?? ''))) ?? offering[0])?.workerId ?? ''
  }

  const addStep = (type, dropAt = null) => {
    const from = dropAt ? null : palette?.from
    const source = from ? steps.find(s => s.tempId === from.stepId) : null
    // After a step inside a box, or dropped on a box: the new step goes into that box.
    const point = dropAt ?? (!source ? palette?.at : null)
    const boxId = source ? source.parentId ?? null : point ? boxAt(steps, point, [], heightOf) : null
    const tempId = boxId ? newBodyId() : newTempId()
    const origin = boxId ? absolutePosition(steps, boxId) : { x: 0, y: 0 }
    const siblings = steps.filter(s => (s.parentId ?? null) === boxId)

    let wanted

    if (dropAt) {
      wanted = { x: dropAt.x - NODE_WIDTH / 2 - origin.x, y: dropAt.y - NODE_HEIGHT / 2 - origin.y }
    } else if (source) {
      wanted = { x: source.positionX + (holdsSteps(source) ? boxSize(steps, source.tempId, heightOf).width : NODE_WIDTH) + H_GAP, y: source.positionY }
    } else if (palette?.at) {
      wanted = { x: palette.at.x - NODE_WIDTH / 2 - origin.x, y: palette.at.y - NODE_HEIGHT / 2 - origin.y }
    } else {
      const rect = canvasRef.current.getBoundingClientRect()
      const center = screenToFlowPosition({ x: rect.left + rect.width / 2, y: rect.top + rect.height / 2 })

      wanted = { x: center.x - NODE_WIDTH / 2, y: center.y - NODE_HEIGHT / 2 }
    }

    const step = {
      tempId,
      // Follows the name until the step is saved or is given a key. Made from the English name,
      // so that a key stays readable whatever the language of the editor.
      key: makeKey(type.keyBase, new Set(steps.map(s => s.key))),
      keyAuto: true,
      nodeType: type.value,
      jobId: '',
      stepName: type.defaultName,
      order: nextOrder(steps),
      config: type.inline ? inlineConfig(type.preset ? workerOffering(type.preset.jobType) : '', type.preset?.jobType ?? '') : (type.config?.() ?? defaultConfig(type.value)),
      inputText: type.preset?.input ? JSON.stringify(type.preset.input, null, 2) : '',
      // An app: a Task on the HTTP worker that calls the connector's first action. The app is kept in the
      // configuration, so the panel knows it before a connection is picked.
      ...(type.app ? appStep(type.app) : {}),
      policy: null,
      delaySeconds: 0,
      ...freePosition(siblings, boxId ? { x: Math.max(BOX_PADDING, wanted.x), y: Math.max(BODY_ORIGIN.y, wanted.y) } : wanted),
      ...(boxId ? { parentId: boxId } : {}),
    }

    commit(d => ({
      ...d,
      steps: [...d.steps, step],
      edges: source
        ? [...d.edges, newEdge(d.edges, { source: source.tempId, sourceHandle: storedPort(source, from.handleId), target: tempId })]
        : d.edges,
    }))
    // A drop from the panel keeps it open for the next step; a click adds one and opens it.
    if (!dropAt) {
      selectStep(tempId)
      setPalette(null)
    }
  }

  const appStep = (definition) => {
    const { config, inputText } = appStepFields(definition, workers)

    return { config: { ...config, app: definition.key }, inputText, service: definition.key }
  }

  // A node type or an app, by the id a palette sends.
  const typeById = async (id) => nodeCatalog.find(t => t.id === id)
    ?? (isAppTypeId(id) ? (knownAppTypes().find(t => t.id === id) ?? (await loadAppTypes()).find(t => t.id === id)) : null)

  // A node type dragged from the workspace's palette is dropped on the canvas where the pointer is.
  const onCanvasDragOver = (event) => {
    if (!event.dataTransfer.types.includes(NODE_DRAG_TYPE)) return
    event.preventDefault()
    event.dataTransfer.dropEffect = 'copy'
  }

  const onCanvasDrop = (event) => {
    const id = event.dataTransfer.getData(NODE_DRAG_TYPE)
    if (!nodeCatalog.some(t => t.id === id) && !isAppTypeId(id)) return
    event.preventDefault()
    const at = screenToFlowPosition({ x: event.clientX, y: event.clientY })
    typeById(id).then(type => type && addStepRef.current(type, at))
  }

  // The workspace's palette adds a step on a click too: in the middle of what is in view.
  const addStepRef = useRef(addStep)
  useEffect(() => { addStepRef.current = addStep })
  useEffect(() => {
    if (!embedded) return undefined

    const onAdd = (event) => {
      typeById(event.detail?.typeId).then(type => type && addStepRef.current(type))
    }

    window.addEventListener(ADD_STEP_EVENT, onAdd)
    return () => window.removeEventListener(ADD_STEP_EVENT, onAdd)
  }, [embedded])

  // The workspace lists what would stop publishing, as it is typed; a problem clicked there is shown here.
  const problems = useMemo(() => (onProblemsChange ? findSaveErrors(doc) : []), [doc, onProblemsChange])

  useEffect(() => {
    onProblemsChange?.(problems)
  }, [problems, onProblemsChange])

  // The guided tour reads what Save checks (a saved workflow keeps a draft, which may be unfinished), so it never
  // sends the user to Save while saving would fail.
  const saveProblems = useMemo(() => findSaveErrors(doc, { draft: isEdit }).map(p => p.message), [doc, isEdit])

  useEffect(() => {
    setTourRequirements('builder', saveProblems)
    return () => setTourRequirements('builder', [])
  }, [saveProblems])

  useEffect(() => {
    if (!embedded) return undefined

    const onShow = (event) => {
      const { stepId, inSettings } = event.detail ?? {}
      if (stepId) selectStep(stepId)
      else if (inSettings) {
        clearSelection()
        setShowSettings(true)
      }
    }

    window.addEventListener(SHOW_PROBLEM_EVENT, onShow)
    return () => window.removeEventListener(SHOW_PROBLEM_EVENT, onShow)
  }, [embedded, selectStep, clearSelection])

  // Escape closes the settings panel.
  useEffect(() => {
    if (!showSettings) return undefined

    const onKey = (event) => { if (event.key === 'Escape') setShowSettings(false) }

    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [showSettings])

  // The workspace's dock was opened: it gets the height, so a step's panel closes. The settings stay; they
  // open beside the canvas and leave the dock its height.
  useEffect(() => {
    if (!embedded) return undefined

    const onClaim = () => clearSelection()

    window.addEventListener(DOCK_CLAIM_EVENT, onClaim)
    return () => window.removeEventListener(DOCK_CLAIM_EVENT, onClaim)
  }, [embedded, clearSelection])

  // Steps left to right in the order they run, as a single undo step.
  const arrange = () => {
    const positions = arrangeSteps(steps, edges, heightOf)

    commit(d => {
      const isMoved = (s) => {
        const to = positions.get(s.tempId)

        return to && (to.x !== s.positionX || to.y !== s.positionY)
      }

      return d.steps.some(isMoved)
        ? { ...d, steps: d.steps.map(s => isMoved(s) ? { ...s, positionX: positions.get(s.tempId).x, positionY: positions.get(s.tempId).y } : s) }
        : d
    })

    setTimeout(() => fitView({ padding: 0.2, duration: 400 }), 50)
  }

  // ── Connections ─────────────────────────────────────────────────────────────
  // A connection as it is drawn on the canvas, with the ports it is stored with.
  const toStored = useCallback((connection) => {
    const target = steps.find(s => s.tempId === connection.target)

    return {
      source: connection.source,
      target: connection.target,
      sourceHandle: storedPort(steps.find(s => s.tempId === connection.source), connection.sourceHandle),
      targetHandle: drawnTarget(target, connection.targetHandle),
    }
  }, [steps])

  const connect = useCallback((connection) => {
    const problem = connectionProblem(edges, connection, null, steps)

    if (problem) { setNotice(problem); return }

    commit(d => ({ ...d, edges: [...d.edges, newEdge(d.edges, connection)] }))
  }, [edges, steps, commit])

  const onConnect = useCallback((connection) => {
    if (connection.source && connection.target) connect(toStored(connection))
  }, [connect, toStored])

  // Connecting from the step panel instead of by dragging.

  const isValidConnection = useCallback(
    (connection) => connectionProblem(edges, toStored(connection), reconnectingRef.current, steps) === null,
    [edges, steps, toStored])

  // A connection dropped on a handle that refused it: say why.
  const onConnectEnd = useCallback((_event, state) => {
    if (state?.isValid !== false || !state.fromNode || !state.toNode || state.fromHandle?.type === state.toHandle?.type) return

    const forwards = state.fromHandle?.type === 'source'
    const [from, to] = forwards ? [state.fromNode, state.toNode] : [state.toNode, state.fromNode]
    const sourceHandle = forwards ? state.fromHandle?.id : state.toHandle?.id

    setNotice(connectionProblem(edges, toStored({ source: from.id, target: to.id, sourceHandle }), reconnectingRef.current, steps))
  }, [edges, steps, toStored])

  const onReconnectStart = useCallback((_event, edge) => { reconnectingRef.current = edge.id }, [])

  const onReconnectEnd = useCallback((event, _edge, _type, state) => {
    onConnectEnd(event, state)
    reconnectingRef.current = null
  }, [onConnectEnd])

  const onReconnect = useCallback((oldEdge, connection) => commit(d => ({
    ...d,
    edges: d.edges.map(e => e.id === oldEdge.id ? { ...e, ...toStored(connection) } : e),
  })), [commit, toStored])

  // ── Canvas ──────────────────────────────────────────────────────────────────
  // Merge kartı kaç dal beklediğini yazıyor; sayı kenarlardan geliyor.
  const incomingCounts = useMemo(() => {
    const counts = new Map()

    for (const edge of shownEdges)
      counts.set(edge.target, (counts.get(edge.target) ?? 0) + 1)

    return counts
  }, [shownEdges])

  const outputsByStep = useMemo(() => {
    const outputs = new Map()

    for (const edge of shownEdges) {
      if (!outputs.has(edge.source)) outputs.set(edge.source, [])
      outputs.get(edge.source).push(edge.sourceHandle)
    }

    return outputs
  }, [shownEdges])

  const [nodes, setNodes] = useState([])
  const nodesRef = useRef(nodes)
  nodesRef.current = nodes

  // How tall a card is: as measured on the canvas, or as its ports make it.
  const heightOf = useCallback((stepId) => {
    const measured = nodesRef.current.find(n => n.id === stepId && n.type === 'flow')?.measured?.height

    return measured ?? cardHeight(shownSteps.find(s => s.tempId === stepId))
  }, [shownSteps])

  // The workspace shows the run it is following on the canvas: each step with how far it got.
  const runByStep = useMemo(() => runOverlay
    ? new Map((runOverlay.stepRuns ?? []).map(stepRun => [String(stepRun.workflowStepId), stepRun]))
    : null, [runOverlay])

  useEffect(() => {
    const selected = new Set(selection.nodes)

    const noteList = noteNodes(notes, noteId => ({
      selected: selected.has(noteId),
      data: {
        editing: noteId === editingNote,
        onEdit: setEditingNote,
        onEditEnd: handleNoteEditEnd,
        onText: handleNoteText,
        onResize: handleNoteResize,
        onDelete: handleDeleteStep,
      },
    }))

    const innerCounts = new Map()

    for (const step of shownSteps)
      if (step.parentId) innerCounts.set(step.parentId, (innerCounts.get(step.parentId) ?? 0) + 1)

    // A box comes before the steps inside it, which are drawn relative to it.
    setNodes(prev => keepNodeState([...noteList, ...parentsFirst(shownSteps).map(step => {
      const isBox = holdsSteps(step)
      const box = isBox ? boxSize(shownSteps, step.tempId, heightOf) : null

      return {
      id: step.tempId,
      type: isBox ? 'box' : 'flow',
      position: { x: step.positionX, y: step.positionY },
      ...(step.parentId ? { parentId: step.parentId } : {}),
      ...(isBox ? { style: { width: box.width, height: box.height } } : {}),
      selected: selected.has(step.tempId),
      data: {
        step,
        ...(isBox ? { box, innerCount: innerCounts.get(step.tempId) ?? 0, dropTarget: dropBox === step.tempId } : {}),
        pinned: id ? step.key in pins && !step.parentId : false,
        jobsMap,
        onDelete: handleDeleteStep,
        onAddNext: handleAddNext,
        onAction: handleNodeAction,
        ports: drawnPorts(step, outputsByStep.get(step.tempId) ?? []),
        connectedPorts: (outputsByStep.get(step.tempId) ?? []).map(port => drawnPort(step, port)),
        incomingCount: incomingCounts.get(step.tempId) ?? 0,
        run: runByStep?.get(step.tempId) ?? null,
        inRun: !!runByStep,
        ...(aiDraft ? { readOnly: true, aiChange: aiDraft.canvas.stepMarks.get(step.tempId) ?? null } : {}),
      },
      }
    })], prev))
  }, [aiDraft, runByStep, shownSteps, notes, editingNote, jobsMap, handleDeleteStep, handleAddNext, handleNodeAction, handleNoteEditEnd, handleNoteText, handleNoteResize, outputsByStep, incomingCounts, selection.nodes, heightOf, dropBox, pins, id])

  useMeasuredHandles(nodes)

  const flowEdges = useMemo(() => {
    const selected = new Set(selection.edges)
    const byId = new Map(shownSteps.map(s => [s.tempId, s]))
    const marks = aiDraft?.canvas.edgeMarks

    return shownEdges.map(edge => ({
      id: edge.id,
      source: edge.source,
      target: edge.target,
      sourceHandle: drawnPort(byId.get(edge.source), edge.sourceHandle),
      targetHandle: drawnTarget(byId.get(edge.target), edge.targetHandle),
      type: 'custom',
      selected: selected.has(edge.id),
      data: { onDelete: handleDeleteEdge, label: edge.label },
      ...defaultEdgeOptions,
      ...(marks?.has(edge.id) ? { className: `wfb-edge--ai-${marks.get(edge.id)}` } : {}),
    }))
  }, [aiDraft, shownEdges, shownSteps, selection.edges, handleDeleteEdge])

  const lastPickAt = useRef(0)
  const onNodesChange = useCallback((changes) => {
    // Sizes and positions while dragging are the canvas's own business.
    const visual = changes.filter(c => c.type === 'dimensions' || c.type === 'position')

    if (visual.length > 0) setNodes(prev => applyNodeChanges(visual, prev))

    const selects = changes.filter(c => c.type === 'select')

    if (selects.some(c => c.selected)) lastPickAt.current = performance.now()

    // The first click of a double click opens the step's panel, which narrows the canvas; the second
    // one then lands on the empty canvas and would unselect the step at once. A bare unselect that
    // soon after a pick is that second click.
    const secondClick = selects.length > 0 && !selects.some(c => c.selected) && performance.now() - lastPickAt.current < 450

    if (selects.length > 0 && !secondClick)
      setSelection(prev => ({ ...prev, nodes: applySelection(prev.nodes, changes) }))

    // The end of a drag, or a move with the arrow keys, is an edit.
    const moved = new Map(changes
      .filter(c => c.type === 'position' && c.dragging === false && c.position)
      .map(c => [c.id, { positionX: Math.round(c.position.x), positionY: Math.round(c.position.y) }]))

    if (moved.size === 0) return

    commit(d => {
      const isMoved = (s) => {
        const to = moved.get(s.tempId)

        return to && (to.positionX !== s.positionX || to.positionY !== s.positionY)
      }

      const withSteps = d.steps.some(isMoved)
        ? { ...d, steps: d.steps.map(s => isMoved(s) ? { ...s, ...moved.get(s.tempId) } : s) }
        : d

      return d.notes.reduce((result, note) => {
        const to = moved.get(note.id)

        return to ? withNote(result, note.id, { x: to.positionX, y: to.positionY }) : result
      }, withSteps)
    }, `move:${[...moved.keys()].sort().join()}`)
  }, [commit])

  // Dragged steps go into the box they are dropped on, or out of the one they were in.
  const dropTargetOf = useCallback((event, dragged) => {
    const ids = dragged.map(n => n.id).filter(nodeId => steps.some(s => s.tempId === nodeId))
    // A step whose box moves with it stays in it.
    const roots = ids.filter(nodeId => !ids.includes(steps.find(s => s.tempId === nodeId)?.parentId))

    if (roots.length === 0) return null

    const target = boxAt(steps, screenToFlowPosition({ x: event.clientX, y: event.clientY }), roots, heightOf)
    const changes = roots.some(nodeId => (steps.find(s => s.tempId === nodeId)?.parentId ?? null) !== target)

    return changes ? { ids, roots, target } : null
  }, [steps, heightOf, screenToFlowPosition])

  const onNodeDrag = useCallback((event, _node, dragged) => {
    const drop = dropTargetOf(event, dragged)
    const next = drop?.target ?? null

    setDropBox(current => current === next ? current : next)
  }, [dropTargetOf])

  const onNodeDragStop = useCallback((event, _node, dragged) => {
    setDropBox(null)

    const drop = dropTargetOf(event, dragged)

    if (!drop) return

    let dropped = 0
    let renamed = new Map()

    commit(d => {
      const result = moveToBox(d, drop.roots, drop.target, newTempId)

      dropped = result.dropped
      renamed = result.ids
      return result.doc
    }, `move:${drop.ids.sort().join()}`)

    // The commit runs at once; what it renamed is known after it.
    setTimeout(() => {
      if (renamed.size > 0) setSelection(prev => ({ ...prev, nodes: prev.nodes.map(nodeId => renamed.get(nodeId) ?? nodeId) }))
      if (dropped > 0) setNotice(t('box.droppedConnections', { count: dropped }))
    }, 0)
  }, [dropTargetOf, commit, t])

  const onEdgesChange = useCallback((changes) => {
    if (changes.some(c => c.type === 'select'))
      setSelection(prev => ({ ...prev, edges: applySelection(prev.edges, changes) }))
  }, [])

  // The panel belongs to a single selected thing.
  const selectedStep = selection.nodes.length === 1 && selection.edges.length === 0
    ? steps.find(s => s.tempId === selection.nodes[0]) ?? null
    : null

  // The settings and a step's panel share the right side: choosing a step closes the settings.
  const selectedStepId = selectedStep?.tempId ?? null
  useEffect(() => {
    if (selectedStepId) setShowSettings(false)
  }, [selectedStepId])

  // In the workspace the step panel and the settings slide out as they came in.
  const [panelStep, panelLeaving] = usePresence(selectedStep, 200, embedded)
  const [settingsShown, settingsLeaving] = usePresence(showSettings, 220)

  // The panel opens under the pointer on the first click of a double click. For a moment after it opens
  // it swallows clicks, so the second one neither acts in it (say, changes the step's type) nor falls
  // through to the canvas and closes it again.
  const panelOpen = panelStep != null
  const panelOpenedAt = useRef(0)
  useEffect(() => {
    if (panelOpen) panelOpenedAt.current = performance.now()
  }, [panelOpen])
  const swallowEarlyClick = useCallback((event) => {
    if (performance.now() - panelOpenedAt.current > 450) return
    event.preventDefault()
    event.stopPropagation()
  }, [])

  const selectedEdge = selection.edges.length === 1 && selection.nodes.length === 0
    ? edges.find(e => e.id === selection.edges[0]) ?? null
    : null

  // The panel takes most of the width; a step it would hide is brought back into view.
  const shownStepId = selectedStep?.tempId ?? null

  useEffect(() => {
    if (!shownStepId) return

    // After the panel has its place.
    const timer = setTimeout(() => {
      const canvas = canvasRef.current?.querySelector('.react-flow')
      const element = canvas?.querySelector(`.react-flow__node[data-id="${CSS.escape(shownStepId)}"]`)

      if (!element) return

      const area = canvas.getBoundingClientRect()
      const card = element.getBoundingClientRect()

      if (card.left >= area.left && card.right <= area.right && card.top >= area.top && card.bottom <= area.bottom) return

      const center = screenToFlowPosition({ x: card.left + card.width / 2, y: card.top + card.height / 2 })

      setCenter(center.x, center.y, { zoom: getZoom(), duration: 300 })
    }, 50)

    return () => clearTimeout(timer)
  }, [shownStepId, screenToFlowPosition, setCenter, getZoom])

  const sample = useSampleRun(id ?? null, selectedStep !== null)

  // Fields of the run input the field picker offers, from the schema being edited.
  const inputSchemaFields = useMemo(() => parseSchemaFields(parseSchema(schemaText).value), [schemaText])

  // ── Load jobs ────────────────────────────────────────────────────────────────
  // A first page only; the step panel's picker searches the server for the rest. Loading
  // every job here meant the canvas could not open until the whole catalogue had arrived.
  useEffect(() => {
    jobService.getAll({ pageNumber: 1, rowCount: 50 })
      .then(r => {
        const page = r?.data?.data || r?.data || []

        // Jobs the loaded workflow already brought in stay.
        setJobs(current => [...page, ...current.filter(j => !page.some(p => p.id === j.id))])
      })
      .catch(() => {})
    workerService.getAll().then(r => setWorkers(r?.data || [])).catch(() => {})
  }, [])

  // Node labels read from `jobsMap`, so a job chosen through search has to land here too.
  const rememberJob = useCallback((job) => {
    if (!job) return

    setJobs(current => current.some(j => j.id === job.id) ? current : [...current, job])
  }, [])

  // ── Load workflow (edit mode) ─────────────────────────────────────────────────
  useEffect(() => {
    if (!isEdit) return

    setLoading(true)
    workflowService.getById(id)
      .then(r => {
        const d = r.data
        const loaded = docFromApi(d)

        setHasDraft(!!d.draft)
        setPublishedVersion(d.version ?? null)

        // Jobs outside the first page are described by the workflow itself.
        for (const step of d.steps ?? [])
          if (step.jobId) rememberJob({ id: step.jobId, displayName: step.jobDisplayName, jobType: step.jobNameInWorker, workerId: step.workerId })

        reset(loaded)
        setSavedKey(docKey(loaded))
        setSelection(noSelection)

        if (loaded.steps.length > 0)
          setTimeout(() => fitView({ padding: 0.2, duration: 400 }), 150)
      })
      .catch(() => showError(t('toast.loadFailed')))
      .finally(() => setLoading(false))
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [id, isEdit])

  // ── Tags ──────────────────────────────────────────────────────────────────────
  const handleAddTag = (e) => {
    if (e.type === 'keydown' && e.key !== 'Enter') return
    e.preventDefault()
    const tag = tagInput.trim()
    if (tag && !form.tags.includes(tag)) setField('tags', [...form.tags, tag])
    setTagInput('')
  }

  // ── Save ──────────────────────────────────────────────────────────────────────

  // The server gives new steps their ids, and it keeps the order they were sent in.
  const adoptServerIds = async (sent) => {
    if (!sent.steps.some(s => isTempId(s.tempId))) return sent

    let saved

    try {
      const workflow = (await workflowService.getById(id)).data

      // A draft holds the steps that were sent.
      saved = workflow.draft ? { ...workflow, ...workflow.draft } : workflow
    } catch (err) {
      // Nothing was lost, but saving again without the new ids would create the steps twice.
      console.error(err)
      await showError(t('toast.readBackFailed'))

      return sent
    }

    const byOrder = (list) => [...list].sort((a, b) => a.order - b.order)
    const savedSteps = byOrder(saved.steps ?? [])
    const ids = new Map()

    // The server lists the steps at the top; those inside a box keep the ids they were sent with.
    byOrder(sent.steps.filter(s => !s.parentId)).forEach((step, index) => {
      if (isTempId(step.tempId) && savedSteps[index]) ids.set(step.tempId, savedSteps[index].id.toString())
    })

    mapAll(d => remapStepIds(d, ids))
    setSelection(prev => ({ ...prev, nodes: prev.nodes.map(nodeId => ids.get(nodeId) ?? nodeId) }))

    return remapStepIds(sent, ids)
  }

  // A problem that stops a save: its step or the settings are opened, and a missing name says where the name is.
  const showProblem = (problem) => {
    if (problem.stepId) selectStep(problem.stepId)
    else if (problem.inSettings || (problem.field === 'name' && embedded)) {
      // The settings and a step's panel share the right side.
      clearSelection()
      setShowSettings(true)
    }

    if (problem.field !== 'name') {
      showError(problem.message)
      return
    }

    showError(
      <>
        {problem.message}
        <span className="wfb-problem-path">
          {embedded ? (
            <>
              <span>{t('problems.whereName')}</span>
              <span className="wfb-problem-crumb"><Icon name="settings" size={16} />{t('toolbar.settings')}</span>
              <Icon name="chevron_right" size={16} />
              <span className="wfb-problem-crumb"><Icon name="badge" size={16} />{t('common:fields.name')}</span>
            </>
          ) : (
            <span>{t('problems.whereNameTop')}</span>
          )}
        </span>
      </>
    ).then(() => setTimeout(() => nameInputRef.current?.focus(), 250))
  }

  // An existing workflow is saved as a draft: new runs keep the published version until it is published.
  const handleSave = async () => {
    if (saving) return false

    // The YAML view applies its text after a pause in typing; a save right after an edit takes the text as it is.
    let current = doc

    if (view === 'yaml' && yamlFlushRef.current) {
      const flushed = yamlFlushRef.current()

      if (flushed.errors) {
        showError(t('yaml.problems', { count: flushed.errors.length }))
        return false
      }

      current = flushed.doc
    }

    const problem = findSaveError(current, { draft: isEdit })

    if (problem) {
      showProblem(problem)
      return false
    }

    setSaving(true)
    try {
      if (isEdit) {
        await workflowService.update(id, { ...toPayload(current), publish: false })
        setSavedKey(docKey(await adoptServerIds(current)))
        setHasDraft(true)
        reportToTour('workflow saved')
        return true
      }

      const res = await workflowService.create(toPayload(current))
      // At once: the guard against leaving with unsaved changes must be gone before the navigation below.
      flushSync(() => setSavedKey(docKey(current)))
      reportToTour('workflow saved')

      // A test asked for before the first save starts on the saved workflow, without a message in between.
      if (pendingTestRef.current) {
        navigate(`/workflows/${res.data}/builder`, { state: { startTest: pendingTestRef.current } })
        pendingTestRef.current = null
        return true
      }

      await showSuccess(t('toast.created'))
      navigate(`/workflows/${res.data}/builder`)
      return true
    } catch (err) {
      showError(err.isValidationError ? err.message : t('toast.saveFailed'))
      console.error(err)
      return false
    } finally {
      setSaving(false)
    }
  }

  // ── Test runs ────────────────────────────────────────────────────────────────
  // A test runs the draft as it is saved; the server copies it onto the run, so editing on changes nothing there.
  const launchTest = async (workflowId, stepKey, input) => {
    setTest({ stepKey, runId: null, status: 'starting' })

    try {
      const response = await workflowService.test({ workflowId, stepKey, input, pinnedOutputs: pinsForTest(pins, steps, stepKey) })
      const runId = response?.data?.id

      if (!runId) throw new Error(response?.message)

      setTest({ stepKey, runId, status: 'running' })
      reportToTour('workflow test started')
      window.dispatchEvent(new CustomEvent(RUN_STARTED_EVENT, { detail: { runId } }))
    } catch (err) {
      setTest(null)
      showError(err.isValidationError || err.message ? err.message : t('test.failed'))
    }
  }

  // Saves first: a new workflow is created (and the test starts once it is open), an edited one saved as a draft.
  const runTest = async (stepKey, input) => {
    if (!isEdit) {
      pendingTestRef.current = { stepKey, input }
      if (!(await handleSave())) pendingTestRef.current = null
      return
    }

    if (isDirty && !(await handleSave())) return

    launchTest(id, stepKey, input)
  }

  const testSchema = parseSchema(schemaText).value
  const testNeedsInput = Object.keys(testSchema?.properties ?? {}).length > 0
  const testBusy = test !== null && test.status !== 'done'

  const handleTest = (stepKey = null) => {
    if (testBusy || saving) return
    if (testNeedsInput) setTestAsk({ stepKey })
    else runTest(stepKey, undefined)
  }

  // The builder attached to the assistant: it reads the workflow as YAML, and a draft it proposes is drawn on the
  // canvas with its changes until the user accepts or discards it in the conversation.
  const assistantEditor = useAssistantEditor({
    kind: 'workflow',
    label: form.name?.trim() || t('aiDraft:editor.workflow'),
    getCurrent: () => (doc.steps.length > 0 ? docToYaml(doc, (id) => jobs.find(j => j.id === id)?.displayName) : ''),
    onDraft: (draft) => readWorkflowDraft(draft, { doc, jobs, newTempId, onJobResolved: rememberJob, onPreview: setAiDraft, t: (key, values) => t(`aiDraft:${key}`, values) }),
    onAccept: () => acceptAiDraft(),
    onDiscard: () => setAiDraft(null),
  })
  const attachAssistant = assistantEditor.attach

  // "Fix with AI" on a failed step of a run opens the builder with the assistant on that step.
  useEffect(() => {
    const aiFix = location.state?.aiFix

    if (loading || !aiFix?.occurrenceId || !aiFix?.stepKey) return

    navigate(location.pathname, { replace: true, state: null })
    setShowSettings(false)
    setSelection(noSelection)
    setView('canvas')
    attachAssistant({ kind: 'fix', occurrenceId: aiFix.occurrenceId, stepKey: aiFix.stepKey, prompt: t('aiDraft:fixPrompt', { step: aiFix.stepKey }) })
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [loading, location.state])

  const acceptAiDraft = useCallback(() => {
    if (!aiDraft) return

    const next = aiDraft.doc

    commit(() => next)
    setAiDraft(null)
  }, [aiDraft, commit])

  // The test a new workflow asked for, once it is saved and open.
  useEffect(() => {
    const pending = location.state?.startTest

    if (!isEdit || loading || !pending) return

    navigate(location.pathname, { replace: true, state: null })
    launchTest(id, pending.stepKey ?? null, pending.input)
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [isEdit, loading, location.state])

  // Follows the test run until it ends; then its results become the sample data the step panels show.
  useEffect(() => {
    if (test?.status !== 'running' || !test.runId) return undefined

    let alive = true
    let timer

    const poll = async () => {
      try {
        const run = (await workflowService.getRunDetail(test.runId))?.data

        if (!alive) return

        if (run && FINISHED_RUN.has(run.status)) {
          setTest(prev => prev?.runId === test.runId ? { ...prev, status: 'done', runStatus: run.status } : prev)
          sample.reload()
          return
        }
      } catch {
        // Tried again.
      }

      if (alive) timer = setTimeout(poll, 1500)
    }

    timer = setTimeout(poll, 800)

    return () => { alive = false; clearTimeout(timer) }
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [test?.status, test?.runId])

  const takeOver = (d) => {
    const loaded = docFromApi(d)

    // Jobs the saved version brings along are named on the canvas.
    for (const step of (d.draft ?? d).steps ?? [])
      if (step.jobId && step.jobDisplayName) rememberJob({ id: step.jobId, displayName: step.jobDisplayName, jobType: step.jobNameInWorker, workerId: step.workerId })

    setChangedElsewhere(null)
    reset(loaded)
    setSavedKey(docKey(loaded))
    setHasDraft(!!d.draft)
    setPublishedVersion(d.version ?? null)
  }

  const reloadWorkflow = async () => takeOver((await workflowService.getById(id)).data)

  // The assistant saved this workflow: the canvas shows it at once, unless that would throw away unsaved edits.
  const [changedElsewhere, setChangedElsewhere] = useState(null)

  useDataChanged(() => {
    if (!isEdit || loading || saving) return

    workflowService.getById(id)
      .then(r => {
        const d = r.data

        if (docKey(docFromApi(d)) === savedKey) {
          setHasDraft(!!d.draft)
          setPublishedVersion(d.version ?? null)
        } else if (isDirty) setChangedElsewhere(d)
        else {
          takeOver(d)
          setSelection(noSelection)
        }
      })
      .catch(() => { /* the canvas stays as it is */ })
  })

  // Saves what is unsaved, shows what publishing changes, and publishes on confirmation.
  const handlePublish = async () => {
    if (saving) return

    const problem = findSaveError(doc)

    if (problem) {
      showProblem(problem)
      return
    }

    if ((isDirty || !hasDraft) && !(await handleSave())) return

    let diff

    try {
      diff = (await workflowService.diff(id, 'published', 'draft')).data
    } catch (err) {
      showError(err.isValidationError ? err.message : t('toast.diffFailed'))
      return
    }

    const confirmed = await showConfirm(
      <>
        <p>{isEmptyDiff(diff) ? t('publish.same') : t('publish.newRuns', { version: publishedVersion })}</p>
        <WorkflowDiffView diff={diff} />
      </>,
      t('publish.title'),
      t('publish.confirm'),
      t('common:actions.cancel')
    )

    if (!confirmed) return

    setSaving(true)
    try {
      const version = (await workflowService.publish(id)).data
      reportToTour('workflow published')
      await reloadWorkflow()
      await showSuccess(t('toast.published', { version }))
    } catch (err) {
      showError(err.isValidationError ? err.message : t('toast.publishFailed'))
    } finally {
      setSaving(false)
    }
  }

  const handleDiscardDraft = async () => {
    const confirmed = await showConfirm(
      t('discard.message', { version: publishedVersion }),
      t('discard.title'),
      t('common:actions.discard'),
      t('discard.keep')
    )

    if (!confirmed) return

    try {
      await workflowService.discardDraft(id)
      reportToTour('workflow draft discarded')
      await reloadWorkflow()
      // The published version may have its steps elsewhere than the draft had them.
      setTimeout(() => fitView({ padding: 0.2, duration: 400 }), 50)
    } catch (err) {
      showError(err.isValidationError ? err.message : t('toast.discardFailed'))
    }
  }

  // ── Copies ──────────────────────────────────────────────────────────────────
  // The selected steps (notes are not copied), with what is inside the boxes among them.
  const selectedStepIds = () => selection.nodes.filter(nodeId => steps.some(s => s.tempId === nodeId))

  /**
   * Pastes copied steps with their connections between them: next to where they were, or at a point on the canvas (in a
   * box when the point is in one). The pasted steps are selected.
   */
  const paste = (clip, at = null) => {
    if (!clip) return

    const boxId = at ? boxAt(steps, at, [], heightOf) : null
    const shift = at ? { x: at.x - NODE_WIDTH / 2, y: at.y - NODE_HEIGHT / 2 } : null
    const { doc: next, pasted } = pasteSteps(doc, clip, { at: shift, boxId, newTempId, copyName: name => t('copyName', { name }) })

    if (pasted.length === 0) return

    commit(() => next)
    setSelection({ nodes: pasted, edges: [] })
  }

  const duplicate = (ids) => paste(copySteps(doc, ids))

  // Steps put in a new TryCatch box, in their place.
  const wrapInTry = (ids) => {
    const chosen = steps.filter(s => ids.includes(s.tempId))

    if (chosen.length === 0) return

    const parentId = chosen[0].parentId ?? null
    const box = {
      tempId: parentId ? newBodyId() : newTempId(),
      key: makeKey('Try catch', new Set(steps.map(s => s.key))),
      jobId: '',
      stepName: t('box.tryName'),
      order: nextOrder(steps),
      inputText: '',
      policy: null,
      delaySeconds: 0,
    }

    commit(d => wrapInTryCatch(d, ids, box, newTempId).doc)
    setSelection({ nodes: [box.tempId], edges: [] })
  }

  const moveOutOfBox = (ids) => {
    const step = steps.find(s => s.tempId === ids[0])
    const outer = step?.parentId ? steps.find(s => s.tempId === step.parentId)?.parentId ?? null : null

    commit(d => moveToBox(d, ids, outer, newTempId).doc)
    clearSelection()
  }

  // ── Right-click menu ────────────────────────────────────────────────────────
  const closeMenu = useCallback(() => setMenu(null), [])

  const openMenu = (event, about) => {
    event.preventDefault()
    setPalette(null)
    setMenu({
      anchor: { left: event.clientX, top: event.clientY },
      at: screenToFlowPosition({ x: event.clientX, y: event.clientY }),
      ...about,
    })
  }

  const copyText = (text) => navigator.clipboard?.writeText(text).catch(() => {})

  const menuItems = () => {
    if (!menu) return []

    const removeItem = (onSelect) => ({ key: 'delete', icon: 'delete_outline', label: t('contextMenu.delete'), shortcut: 'Del', danger: true, onSelect })

    if (menu.kind === 'note') {
      return [
        { key: 'edit', icon: 'edit', label: t('contextMenu.editNote'), shortcut: 'Enter', onSelect: () => { selectStep(menu.id); setEditingNote(menu.id) } },
        'separator',
        removeItem(() => { commit(d => without(d, [menu.id], [])); clearSelection() }),
      ]
    }

    if (menu.kind === 'edge') {
      return [
        { key: 'edit', icon: 'tune', label: t('contextMenu.editConnection'), onSelect: () => selectEdge(menu.id) },
        'separator',
        removeItem(() => { handleDeleteEdge(menu.id); clearSelection() }),
      ]
    }

    if (menu.kind === 'step') {
      const step = steps.find(s => s.tempId === menu.id)

      if (!step) return []

      // Several steps selected, this one among them: what can be done to all of them.
      const group = selectedStepIds()

      if (group.length > 1 && group.includes(step.tempId)) {
        const sameBox = group.every(stepId => (steps.find(s => s.tempId === stepId)?.parentId ?? null) === (step.parentId ?? null))

        return [
          { key: 'duplicate', icon: 'content_copy', label: t('contextMenu.duplicateAll', { count: group.length }), shortcut: 'Ctrl D', onSelect: () => duplicate(group) },
          { key: 'copy', icon: 'file_copy', label: t('contextMenu.copyAll', { count: group.length }), shortcut: 'Ctrl C', onSelect: () => setClipboard(copySteps(doc, group)) },
          ...(sameBox ? [{ key: 'wrap', icon: 'shield', label: t('contextMenu.wrapInTry'), onSelect: () => wrapInTry(group) }] : []),
          ...(sameBox && step.parentId ? [{ key: 'moveOut', icon: 'logout', label: t('contextMenu.moveOutOfBox'), onSelect: () => moveOutOfBox(group) }] : []),
          { key: 'toggleDisabled', icon: 'pause_circle', label: t('contextMenu.toggleDisabledAll'), shortcut: 'D', onSelect: () => toggleDisabled(group) },
          'separator',
          removeItem(() => { commit(d => without(d, group, [])); clearSelection() }),
        ]
      }

      return [
        { key: 'edit', icon: 'edit', label: t('contextMenu.edit'), shortcut: 'Enter', onSelect: () => selectStep(step.tempId) },
        { key: 'addNext', icon: 'add', label: t('contextMenu.addNext'), onSelect: () => setPalette({ anchor: menu.anchor, from: { stepId: step.tempId, handleId: null } }) },
        'separator',
        { key: 'duplicate', icon: 'content_copy', label: t('contextMenu.duplicate'), shortcut: 'Ctrl D', onSelect: () => duplicate([step.tempId]) },
        { key: 'copy', icon: 'file_copy', label: t('contextMenu.copy'), shortcut: 'Ctrl C', onSelect: () => setClipboard(copySteps(doc, [step.tempId])) },
        { key: 'copyReference', icon: 'link', label: t('contextMenu.copyReference'), onSelect: () => copyText(`{{ steps.${step.key}.result }}`) },
        ...(canBeDisabled(step)
          ? [{ key: 'toggleDisabled', icon: step.disabled ? 'play_circle' : 'pause_circle', label: t(step.disabled ? 'contextMenu.enable' : 'contextMenu.disable'), shortcut: 'D', onSelect: () => toggleDisabled([step.tempId]) }]
          : []),
        ...(isInlineTask(step) && isEdit && !isTempId(step.tempId)
          ? [{ key: 'promote', icon: 'upgrade', label: t('inlineTasks:menu.promote'), onSelect: () => promoteStep(step) }]
          : []),
        ...(step.nodeType === NODE_TYPE.task && !isInlineTask(step) && step.jobId && !step.parentId
          ? [{ key: 'inline', icon: 'bolt', label: t('inlineTasks:menu.convert'), onSelect: () => convertToInline(step) }]
          : []),
        { key: 'wrap', icon: 'shield', label: t('contextMenu.wrapInTry'), onSelect: () => wrapInTry([step.tempId]) },
        ...(step.parentId ? [{ key: 'moveOut', icon: 'logout', label: t('contextMenu.moveOutOfBox'), onSelect: () => moveOutOfBox([step.tempId]) }] : []),
        ...(id && !step.parentId && step.key in pins
          ? [{ key: 'unpin', icon: 'keep_off', label: t('pin.unpin'), onSelect: () => setPin(step.key, undefined) }]
          : []),
        'separator',
        removeItem(() => { handleDeleteStep(step.tempId); clearSelection() }),
      ]
    }

    return [
      { key: 'addStep', icon: 'add', label: t('contextMenu.addStepHere'), shortcut: 'Ctrl K', onSelect: () => setPalette({ anchor: menu.anchor, from: null, at: menu.at }) },
      { key: 'paste', icon: 'content_paste', label: t('contextMenu.paste'), shortcut: 'Ctrl V', disabled: !clipboard, onSelect: () => paste(clipboard, menu.at) },
      { key: 'note', icon: 'sticky_note_2', label: t('contextMenu.addNoteHere'), onSelect: () => addNote(menu.at) },
      'separator',
      { key: 'arrange', icon: 'auto_fix_high', label: t('contextMenu.autoLayout'), disabled: steps.length === 0, onSelect: arrange },
      { key: 'fit', icon: 'fit_screen', label: t('contextMenu.fitView'), onSelect: () => fitView({ padding: 0.2, duration: 300 }) },
      { key: 'selectAll', icon: 'select_all', label: t('contextMenu.selectAll'), disabled: steps.length + notes.length === 0, onSelect: () => setSelection({ nodes: [...steps.map(s => s.tempId), ...notes.map(n => n.id)], edges: [] }) },
    ]
  }

  // The job behind an inline step becomes a job of its own, saved first so the server sees the step as it is here.
  const promoteStep = async (step) => {
    if (isDirty && !(await handleSave())) return

    try {
      const response = await workflowService.promoteStep({ workflowId: id, stepId: step.tempId })
      const jobId = response?.data

      await reloadWorkflow()
      if (jobId) jobService.getById(jobId).then(r => rememberJob(r?.data)).catch(() => {})
      showSuccess(t('inlineTasks:menu.promoted'))
    } catch (err) {
      showError(err.isValidationError ? err.message : t('inlineTasks:menu.promoteFailed'))
    }
  }

  // The job's worker, job type and data move into the step; the job itself stays as it is.
  const convertToInline = async (step) => {
    try {
      const job = (await jobService.getById(step.jobId))?.data

      updateStep(inlineFromJob(step, { workerId: job?.workerId, jobType: job?.jobType, jobData: job?.jobData }))
    } catch {
      showError(t('inlineTasks:editor.convertFailed'))
    }
  }

  nodeActionRef.current = (action, stepId, event) => {
    event.stopPropagation()
    const step = steps.find(s => s.tempId === stepId)

    if (!step) return

    const rect = event.currentTarget.getBoundingClientRect()
    const anchor = { left: rect.left, top: rect.bottom + 4 }

    switch (action) {
      case 'edit': selectStep(stepId); break
      case 'addNext': setPalette({ anchor, from: { stepId, handleId: null } }); break
      case 'duplicate': duplicate([stepId]); break
      case 'toggleDisabled': toggleDisabled([stepId]); break
      case 'test': handleTest(step.key); break
      case 'delete': handleDeleteStep(stepId); clearSelection(); break
      case 'more':
        setPalette(null)
        setMenu({ anchor, at: { x: step.positionX, y: step.positionY }, kind: 'step', id: stepId })
        break
      default: break
    }
  }

  const menuTitle = menu?.kind === 'step'
    ? steps.find(s => s.tempId === menu.id)?.stepName
    : menu?.kind === 'note' ? t('contextMenu.note') : menu?.kind === 'edge' ? t('contextMenu.connection') : null

  // ── Keyboard ──────────────────────────────────────────────────────────────────
  const handleKeyDown = (e) => {
    if (modalProps.isOpen || document.querySelector('.modal-overlay')) return

    const mod = e.ctrlKey || e.metaKey
    const key = e.key.toLowerCase()
    const target = e.target instanceof Element ? e.target : document.body

    if (mod && key === 's') {
      e.preventDefault()
      handleSave()
      return
    }

    // Ctrl+Shift+K is the command palette's (hooks/useGlobalShortcuts); plain Ctrl+K stays the builder's.
    if (mod && key === 'k' && !e.shiftKey) {
      e.preventDefault()
      togglePalette()
      return
    }

    if (mod && (key === 'z' || key === 'y') && !target.closest(ownUndo)) {
      e.preventDefault()

      if (key === 'y' || e.shiftKey) redo()
      else undo()

      return
    }

    // From here on the keys mean something else while typing or working in a panel.
    if (target.closest('input, textarea, [contenteditable="true"], .wfb-config-panel, .wfb-settings-bar, .wfb-palette, .mv-select-panel')) return

    if (!mod && !e.altKey && key === 'd' && selection.nodes.length > 0) {
      e.preventDefault()
      toggleDisabled(selection.nodes)
      return
    }

    if ((e.key === 'Delete' || e.key === 'Backspace') && (selection.nodes.length > 0 || selection.edges.length > 0)) {
      e.preventDefault()
      commit(d => without(d, selection.nodes, selection.edges))
      clearSelection()
      return
    }

    if (e.key === 'Enter' && selection.nodes.length === 1 && notes.some(n => n.id === selection.nodes[0]) && !target.closest('button, a')) {
      e.preventDefault()
      setEditingNote(selection.nodes[0])
      return
    }

    if (mod && key === 'a') {
      e.preventDefault()
      setSelection({ nodes: [...steps.map(s => s.tempId), ...notes.map(n => n.id)], edges: [] })
      return
    }

    if (mod && key === 'c' && selectedStepIds().length > 0 && !window.getSelection()?.toString()) {
      e.preventDefault()
      setClipboard(copySteps(doc, selectedStepIds()))
      return
    }

    if (mod && key === 'x' && selectedStepIds().length > 0 && !window.getSelection()?.toString()) {
      e.preventDefault()
      setClipboard(copySteps(doc, selectedStepIds()))
      commit(d => without(d, selectedStepIds(), []))
      clearSelection()
      return
    }

    if (mod && key === 'v' && clipboard) {
      e.preventDefault()
      paste(clipboard)
      return
    }

    if (mod && key === 'd' && selectedStepIds().length > 0) {
      e.preventDefault()
      duplicate(selectedStepIds())
      return
    }

    if (mod && key === 'g' && selectedStepIds().length > 0) {
      e.preventDefault()
      wrapInTry(selectedStepIds())
    }
  }

  const keyDownRef = useRef(handleKeyDown)

  useEffect(() => {
    keyDownRef.current = handleKeyDown
  })

  useEffect(() => {
    const listener = (e) => keyDownRef.current(e)

    window.addEventListener('keydown', listener)

    return () => window.removeEventListener('keydown', listener)
  }, [])

  // While the builder is on screen the command palette offers "Add a step", and leaves Ctrl+K to it.
  const togglePaletteRef = useRef(togglePalette)

  useEffect(() => {
    togglePaletteRef.current = togglePalette
  })

  useEffect(() => registerCommand(COMMANDS.addWorkflowStep, () => togglePaletteRef.current()), [])

  // ─────────────────────────────────────────────────────────────────────────────

  if (loading) {
    // The workspace has its own title row; only the canvas waits here.
    if (embedded) {
      return (
        <div className="wfb-page">
          <div className="wfb-canvas-wrapper">
            <Skeleton variant="rectangular" width="100%" height="100%" />
          </div>
        </div>
      )
    }

    // Düzenleyicinin kendisi bir tuval; iskelet araç çubuğunu ve tuval alanını
    // taklit ediyor, böylece yükleme bitince yerleşim sıçramıyor.
    return (
      <div className="wfb-page">
        <div className="wfb-toolbar">
          <Skeleton variant="rectangular" width={34} height={34} />
          <Skeleton variant="rectangular" width={220} height={34} />
          <div style={{ marginLeft: 'auto', display: 'flex', gap: '0.625rem' }}>
            <Skeleton variant="rectangular" width={110} height={34} />
            <Skeleton variant="rectangular" width={90} height={34} />
          </div>
        </div>
        <div className="wfb-canvas-wrapper">
          <Skeleton variant="rectangular" width="100%" height="100%" />
        </div>
      </div>
    )
  }

  const toolbarActions = (
    <div className="wfb-toolbar-right">
      {isDirty && <span className="wfb-unsaved" data-tour-state="unsaved">{t('toolbar.unsaved')}</span>}
      {isEdit && hasDraft && !isDirty && (
        <span className="wfb-draft-chip" title={t('toolbar.draftTitle', { version: publishedVersion })}>{t('toolbar.draft')}</span>
      )}
      <span className="wfb-step-count">{t('toolbar.steps', { count: steps.length })}</span>
      <button className="wfb-toolbar-btn" onClick={undo} disabled={!canUndo} title={t('toolbar.undoShortcut')} aria-label={t('toolbar.undo')}>
        <Icon name="undo" size={17} />
      </button>
      <button className="wfb-toolbar-btn" onClick={redo} disabled={!canRedo} title={t('toolbar.redoShortcut')} aria-label={t('toolbar.redo')}>
        <Icon name="redo" size={17} />
      </button>
      <button
        className="wfb-toolbar-btn"
        data-tour="builder.auto-layout"
        onClick={arrange}
        disabled={steps.length === 0}
        title={t('toolbar.autoLayoutTitle')}
      >
        <Icon name="auto_fix_high" size={17} /> {t('toolbar.autoLayout')}
      </button>
      <button
        className={`wfb-toolbar-btn${showSettings ? ' wfb-toolbar-btn--pressed' : ''}`}
        data-tour="builder.settings"
        aria-expanded={showSettings}
        onClick={() => {
          if (!showSettings) clearSelection()
          setShowSettings(p => !p)
        }}
      >
        <Icon name="settings" size={17} /> {t('toolbar.settings')}
      </button>
      <button className="wfb-toolbar-btn" data-tour="builder.test" onClick={() => handleTest(null)} disabled={steps.length === 0 || saving || testBusy} title={t('test.runTitle')}>
        <Icon name={testBusy ? 'hourglass_empty' : 'science'} size={17} /> {t('test.run')}
      </button>
      <button
        ref={addButtonRef}
        data-tour="builder.add-step"
        aria-expanded={!!palette}
        className="wfb-toolbar-btn wfb-toolbar-btn--add"
        onClick={togglePalette}
        title={t('toolbar.addStepShortcut')}
      >
        <Icon name="add" size={17} /> {t('toolbar.addStep')}
      </button>
      {isEdit && hasDraft && (
        <button className="wfb-toolbar-btn" data-tour="builder.discard-draft" onClick={handleDiscardDraft} disabled={saving} title={t('toolbar.discardDraftTitle')}>
          <Icon name="delete_sweep" size={17} /> {t('toolbar.discardDraft')}
        </button>
      )}
      <button
        className={`wfb-toolbar-btn${isEdit ? '' : ' wfb-toolbar-btn--save'}`}
        data-tour="builder.save"
        onClick={handleSave}
        disabled={saving}
        title={isEdit ? t('toolbar.saveDraftTitle') : t('toolbar.saveTitle')}
      >
        <Icon name={saving ? 'hourglass_empty' : 'save'} size={17} />
        {saving ? t('common:state.saving') : isEdit ? t('toolbar.saveDraft') : t('common:actions.save')}
      </button>
      {isEdit && (
        <button className="wfb-toolbar-btn wfb-toolbar-btn--save" data-tour="builder.publish" onClick={handlePublish} disabled={saving || (!hasDraft && !isDirty)} title={t('toolbar.publishTitle')}>
          <Icon name="publish" size={17} /> {t('toolbar.publish')}
        </button>
      )}
    </div>
  )

  return (
    <div className="wfb-page">
      {/* In the workspace the actions sit in its title row, and the name and the active switch in the
          settings: the canvas starts right under the title. */}
      {embedded && toolbarSlot && createPortal(toolbarActions, toolbarSlot)}

      {/* ── Toolbar ── */}
      {!embedded && (
      <div className="wfb-toolbar">
        <div className="wfb-toolbar-left">
          {/* In the workspace its own bar leads back; a second arrow would only repeat it. */}
          {!embedded && (
            <Link to={isEdit ? `/workflows/${id}` : '/workflows'} className="wfb-back-btn" title={t('common:actions.back')}>
              <Icon name="arrow_back" size={22} />
            </Link>
          )}
          <label className="wfb-active-toggle">
            <input
              type="checkbox"
              checked={form.isActive}
              onChange={e => setField('isActive', e.target.checked)}
            />
            <span className={`wfb-active-label ${form.isActive ? 'is-active' : 'is-inactive'}`}>
              {form.isActive ? t('common:values.active') : t('common:values.inactive')}
            </span>
          </label>
          |
          <input
            ref={embedded ? undefined : nameInputRef}
            className="wfb-name-input"
            value={form.name}
            data-tour="builder.name"
            onChange={e => setField('name', e.target.value, true)}
            placeholder={t('toolbar.namePlaceholder')}
          />
        </div>

        {toolbarActions}
      </div>
      )}

      {/* ── Settings Bar ── */}

      {/* ── Canvas + Config Panel ── */}
      <div className="wfb-canvas-wrapper" ref={canvasRef} onDragOver={onCanvasDragOver} onDrop={onCanvasDrop}>
        {test && (
          <div className={`wfb-test-banner is-${test.status === 'done' ? TEST_OUTCOME[test.runStatus] ?? 'completed' : 'running'}`} role="status">
            <Icon name={test.status !== 'done' ? 'progress_activity' : test.runStatus === 2 ? 'check_circle' : 'error'} size={18} />
            <span>
              {test.status !== 'done'
                ? (test.stepKey ? t('test.stepRunning', { name: steps.find(s => s.key === test.stepKey)?.stepName ?? test.stepKey }) : t('test.running'))
                : t(`test.outcome.${TEST_OUTCOME[test.runStatus] ?? 'completed'}`)}
              {test.status === 'done' && test.stepKey && <span className="wfb-test-banner-hint"> {t('test.seeOutput')}</span>}
            </span>
            {test.runId && <Link to={`/workflows/${id}/runs/${test.runId}`}>{t('test.openRun')}</Link>}
            {test.status === 'done' && (
              <button type="button" onClick={() => setTest(null)} aria-label={t('common:actions.close')}>
                <Icon name="close" size={16} />
              </button>
            )}
          </div>
        )}
        {testAsk && (
          <TestInputDialog
            schema={testSchema}
            stepName={testAsk.stepKey ? steps.find(s => s.key === testAsk.stepKey)?.stepName ?? testAsk.stepKey : null}
            onCancel={() => setTestAsk(null)}
            onStart={input => { const { stepKey } = testAsk; setTestAsk(null); runTest(stepKey, input) }}
          />
        )}
        {paletteMounted && (
          <NodePalette
            onPick={addStep}
            onClose={closePalette}
            leaving={!palette}
            onExited={unmountPalette}
            onAddTrigger={embedded ? () => {
              setPalette(null)
              // Triggers belong to a saved workflow: a new one has no triggers panel to open yet.
              if (isEdit) window.dispatchEvent(new CustomEvent(ADD_TRIGGER_EVENT))
              else showWarning(t('addPanel.trigger.saveFirst'))
            } : null}
          />
        )}
        {/* The workflow on the canvas, or as YAML in the format of the CLI; both edit the same workflow. */}
        <div className="wfb-view-tabs" role="tablist" aria-label={t('yaml.views')}>
          <button type="button" role="tab" data-tour="builder.canvas" aria-selected={view === 'canvas'} className={view === 'canvas' ? 'is-active' : ''} onClick={() => setView('canvas')}>
            <Icon name="schema" size={15} /> {t('yaml.canvas')}
          </button>
          <button type="button" role="tab" data-tour="builder.yaml" aria-selected={view === 'yaml'} className={view === 'yaml' ? 'is-active' : ''} onClick={() => { clearSelection(); setShowSettings(false); setView('yaml') }}>
            <Icon name="code" size={15} /> YAML
          </button>
        </div>
        {view === 'yaml' && (
          <div className="wfb-yaml-pane">
            {canvasTop && <div className="wfb-yaml-top">{canvasTop}</div>}
            <YamlView doc={doc} jobs={jobs} onApply={next => commit(() => next, 'yaml')} onJobResolved={rememberJob} newTempId={newTempId} flushRef={yamlFlushRef} />
          </div>
        )}
        <ReactFlow
          nodes={nodes}
          edges={flowEdges}
          onNodesChange={onNodesChange}
          onNodeDrag={onNodeDrag}
          onNodeDragStop={onNodeDragStop}
          onEdgesChange={onEdgesChange}
          onConnect={onConnect}
          onConnectEnd={onConnectEnd}
          isValidConnection={isValidConnection}
          onReconnect={onReconnect}
          onReconnectStart={onReconnectStart}
          onReconnectEnd={onReconnectEnd}
          onNodeContextMenu={(event, node) => openMenu(event, { kind: notes.some(n => n.id === node.id) ? 'note' : 'step', id: node.id })}
          onEdgeContextMenu={(event, edge) => openMenu(event, { kind: 'edge', id: edge.id })}
          onPaneContextMenu={(event) => openMenu(event, { kind: 'canvas' })}
          nodeTypes={nodeTypes}
          edgeTypes={edgeTypes}
          defaultEdgeOptions={defaultEdgeOptions}
          proOptions={{ hideAttribution: true }}
          fitView
          fitViewOptions={{ padding: 0.2 }}
          // Deleting is handled with the other shortcuts, as a single undo step.
          deleteKeyCode={null}
          // Dragging a node must not open its panel.
          selectNodesOnDrag={false}
          // A double click on a step opens its panel; it does not zoom the canvas under it.
          zoomOnDoubleClick={false}
          // Bağlantı bırakılırken bu yarıçap içindeki en yakın noktaya oturuyor.
          // Varsayılan 20px, yani imleci neredeyse noktanın üstüne getirmek gerekiyordu.
          connectionRadius={45}
          // Shift and a drag draws a box that selects the steps in it; Ctrl (Cmd) and a click adds a step to the selection.
          selectionKeyCode="Shift"
          nodesDraggable={!aiDraft}
          nodesConnectable={!aiDraft}
          elementsSelectable={!aiDraft}
          className={'wfb-reactflow' + (aiDraft ? ' wfb-reactflow--ai' : '')}
          style={{ width: '100%', height: '100%', ...(view === 'yaml' ? { display: 'none' } : {}) }}
        >
          <Background variant="dots" gap={16} size={1} color="var(--border-color)" />
          <Controls showInteractive={false} />
          <MiniMap
            nodeStrokeWidth={3}
            pannable
            zoomable
            nodeColor={miniMapColor}
            maskColor="rgba(0,0,0,0.35)"
            style={{ background: 'var(--bg-secondary)' }}
          />

          {canvasTop && (
            <Panel position="top-center" className="wfb-canvas-top">{canvasTop}</Panel>
          )}

          {changedElsewhere && (
            <Panel position="top-center" className={canvasTop ? 'wfb-below-top' : ''}>
              <ChangedNotice
                onLoad={() => { takeOver(changedElsewhere); setSelection(noSelection); setChangedElsewhere(null) }}
                onKeep={() => { setSavedKey(docKey(docFromApi(changedElsewhere))); setChangedElsewhere(null) }}
              />
            </Panel>
          )}

          {notice && (
            <Panel position="top-center" className={'wfb-notice' + (canvasTop ? ' wfb-below-top' : '')} role="status">
              <Icon name="warning" size={16} /> {notice}
            </Panel>
          )}

          {steps.length === 0 && (
            <Panel position="top-center" className={'wfb-empty-hint' + (canvasTop ? ' wfb-below-top' : '')}>
              <Icon name="add_circle_outline" size={18} />
              <Trans t={t} i18nKey="canvas.empty" components={{ b: <strong /> }} />
            </Panel>
          )}
        </ReactFlow>

        {/* The settings open beside the canvas, on the right like a step's panel, and scroll inside. */}
        {settingsShown && (
        <aside className={'wfb-settings-bar' + (settingsLeaving ? ' is-leaving' : '')} inert={settingsLeaving || undefined} data-tour-scope="builder.settings-form" aria-label={t('toolbar.settings')}>
          <div className="wfb-settings-head">
            <h2><Icon name="settings" size={18} /> {t('toolbar.settings')}</h2>
            <button type="button" className="wfb-config-close" onClick={() => setShowSettings(false)} title={t('common:actions.close')} aria-label={t('common:actions.close')}>
              <Icon name="close" size={18} />
            </button>
          </div>
          {/* In the workspace the name and the active switch live here, not over the canvas. */}
          {embedded && (
            <div className="wfb-settings-row">
              <div className="wfb-setting-field">
                <label>{t('common:fields.name')}</label>
                <input
                  ref={nameInputRef}
                  className="wfb-input"
                  value={form.name}
                  data-tour="builder.name"
                  onChange={e => setField('name', e.target.value, true)}
                  placeholder={t('toolbar.namePlaceholder')}
                />
              </div>
              <div className="wfb-setting-field wfb-setting-switch">
                <Switch
                  checked={form.isActive}
                  onChange={checked => setField('isActive', checked)}
                  label={form.isActive ? t('common:values.active') : t('common:values.inactive')}
                />
              </div>
            </div>
          )}
          <div className="wfb-settings-row">
            <div className="wfb-setting-field">
              <label>{t('common:fields.description')}</label>
              <textarea
                className="wfb-input wfb-description-input"
                rows={2}
                value={form.description}
                onChange={e => setField('description', e.target.value, true)}
                placeholder={t('settings.descriptionPlaceholder')}
              />
            </div>

            <div className="wfb-setting-field">
              <label>{t('common:fields.tags')}</label>
              <div className="wfb-tags-row">
                {form.tags.map(tag => (
                  <span key={tag} className="wfb-tag">
                    {tag}
                    <button onClick={() => setField('tags', form.tags.filter(x => x !== tag))} aria-label={t('fields.remove', { name: tag })}>×</button>
                  </span>
                ))}
                <input
                  className="wfb-tag-input"
                  value={tagInput}
                  onChange={e => setTagInput(e.target.value)}
                  onKeyDown={handleAddTag}
                  onBlur={handleAddTag}
                  placeholder={t('settings.addTag')}
                />
              </div>
            </div>

            <div className="wfb-setting-field wfb-setting-field--sm">
              <label>{t('settings.failureStrategy')}</label>
              <Select
                className="wfb-select"
                value={form.failureStrategy}
                onChange={e => setField('failureStrategy', Number(e.target.value))}
              >
                {failureStrategies.map(s => <option key={s.value} value={s.value}>{t(`settings.failureStrategies.${s.key}`)}</option>)}
              </Select>
            </div>

            <div className="wfb-setting-field wfb-setting-field--xs">
              <label>{t('settings.maxRetries')}</label>
              <input
                className="wfb-input"
                type="number"
                min={0}
                value={form.maxStepRetries}
                onChange={e => setField('maxStepRetries', Number(e.target.value) || 0, true)}
              />
            </div>

            <div className="wfb-setting-field wfb-setting-field--xs">
              <label title={t('settings.maxRetryAfterHint')}>{t('settings.maxRetryAfter')}</label>
              <input
                className="wfb-input"
                type="number"
                min={0}
                value={form.maxRetryAfter}
                onChange={e => setField('maxRetryAfter', Number(e.target.value) || 0, true)}
              />
            </div>

            <div className="wfb-setting-field wfb-setting-field--xs">
              <label>{t('settings.timeout')}</label>
              <input
                className="wfb-input"
                type="number"
                min={0}
                value={form.timeoutSeconds}
                onChange={e => setField('timeoutSeconds', e.target.value, true)}
                placeholder={t('common:state.none')}
              />
            </div>
          </div>

          <div className="wfb-settings-row">
            <div className="wfb-setting-field wfb-setting-field--full">
              <label title={t('settings.cronHint')}>{t('settings.cron')}</label>
              <CronExpressionInput
                value={form.cronExpression}
                onChange={e => setField('cronExpression', e.target.value, true)}
              />
            </div>
          </div>

          <div className="wfb-settings-row wfb-settings-row--wrap">
            <div className="wfb-setting-field wfb-setting-field--sm">
              <label htmlFor="wfbTimeZone" title={t('settings.timeZoneHint')}>{t('settings.timeZone')}</label>
              <TimeZonePicker id="wfbTimeZone" value={form.timeZoneId} onChange={e => setField('timeZoneId', e?.target ? e.target.value : e)} />
            </div>
            <div className="wfb-setting-field wfb-setting-field--sm">
              <label title={t('settings.overlapHint')}>{t('settings.overlap')}</label>
              <Select className="wfb-select" value={form.overlapPolicy} onChange={e => setField('overlapPolicy', Number(e.target.value))} aria-label={t('settings.overlap')}>
                <option value={0}>{t('settings.overlapPolicies.allow')}</option>
                <option value={1}>{t('settings.overlapPolicies.skip')}</option>
                <option value={2}>{t('settings.overlapPolicies.queue')}</option>
                <option value={3}>{tx('policies.groupRoundRobin')}</option>
                <option value={4}>{tx('policies.cancelInProgress')}</option>
                <option value={5}>{tx('policies.cancelNewest')}</option>
              </Select>
            </div>
            <div className="wfb-setting-field wfb-setting-field--xs">
              <label title={t('settings.maxConcurrentHint')}>{t('settings.maxConcurrent')}</label>
              <input className="wfb-input" type="number" min={1} value={form.maxConcurrentRuns} placeholder="1" disabled={Number(form.overlapPolicy) === 0}
                onChange={e => setField('maxConcurrentRuns', e.target.value, true)} aria-label={t('settings.maxConcurrentRuns')} />
            </div>
            <div className="wfb-setting-field wfb-setting-field--sm">
              <label htmlFor="wfbConcurrencyKey"><InfoTip text={tx('concurrency.keyHint', { example: '{{input.customerId}}' })} />{tx('concurrency.key')}</label>
              <input id="wfbConcurrencyKey" className="wfb-input" type="text" maxLength={500} value={form.concurrencyKey} placeholder="{{input.customerId}}"
                disabled={Number(form.overlapPolicy) === 0} onChange={e => setField('concurrencyKey', e.target.value, true)} />
            </div>
            <div className="wfb-setting-field wfb-setting-field--sm">
              <label htmlFor="wfbConcurrencyGroup"><InfoTip text={tx('concurrency.groupHint')} />{tx('concurrency.group')}</label>
              <input id="wfbConcurrencyGroup" className="wfb-input" type="text" maxLength={100} value={form.concurrencyGroup} placeholder={tx('concurrency.groupPlaceholder')}
                disabled={Number(form.overlapPolicy) === 0} onChange={e => setField('concurrencyGroup', e.target.value, true)} />
            </div>
            <div className="wfb-setting-field wfb-setting-field--xs">
              <label title={t('settings.deadlineHint')}>{t('settings.deadline')}</label>
              <input className="wfb-input" type="number" min={1} value={form.deadlineSeconds} placeholder={t('common:state.none')}
                onChange={e => setField('deadlineSeconds', e.target.value, true)} aria-label={t('settings.deadlineSeconds')} />
            </div>
            <div className="wfb-setting-field">
              <label title={t('settings.scheduleInputHint')}>{t('settings.scheduleInput')}</label>
              <textarea className="wfb-input wfb-schedule-input" rows={1} value={form.scheduleInputText} placeholder="{}" spellCheck={false}
                onChange={e => setField('scheduleInputText', e.target.value, true)} aria-label={t('settings.scheduleInputLabel')} />
            </div>
          </div>

          <div className="wfb-settings-row">
            <div className="wfb-setting-field wfb-setting-field--full wfb-setting-switch">
              <Switch
                checked={form.exposeAsTool === true}
                onChange={checked => setField('exposeAsTool', checked)}
                label={t('settings.exposeAsTool')}
                hint={t('settings.exposeAsToolHint')}
              />
            </div>
          </div>

          <div className="wfb-settings-row">
            <InputSchemaEditor
              text={schemaText}
              onChange={(text, mergeKey = null) => commit(d => d.schemaText === text ? d : { ...d, schemaText: text }, mergeKey)}
            />
          </div>
        </aside>
        )}

        {panelStep && (
          <div className={'wfb-config-presence' + (panelLeaving ? ' is-leaving' : '')}
            inert={panelLeaving || undefined}
            onPointerDownCapture={swallowEarlyClick}
            onMouseDownCapture={swallowEarlyClick}
            onClickCapture={swallowEarlyClick}
            onDoubleClickCapture={swallowEarlyClick}
          >
          <StepConfigPanel
            key={panelStep.tempId}
            step={panelStep}
            jobs={jobs}
            onJobResolved={rememberJob}
            allSteps={steps}
            edges={edges}
            schemasMap={schemasMap}
            onChange={updateStep}
            onSelectEdge={edgeId => { setEdgeBackTo(panelStep.tempId); selectEdge(edgeId) }}
            onDeleteEdge={handleDeleteEdge}
            onClose={clearSelection}
            workflowId={id ?? null}
            sample={sample}
            onRenameKey={renameKey}
            inputSchemaFields={inputSchemaFields}
            workers={workers}
            onTest={() => handleTest(panelStep.key)}
            testing={testBusy && test?.stepKey === panelStep.key}
            pinned={pins[panelStep.key]}
            onPin={value => setPin(panelStep.key, value)}
          />
          </div>
        )}

        {!panelStep && selectedEdge && (
          <EdgeConfigPanel
            edge={selectedEdge}
            steps={steps}
            onChange={updateEdge}
            onDelete={handleDeleteEdge}
            onClose={clearSelection}
            onBack={edgeBackTo && steps.some(s => s.tempId === edgeBackTo) ? () => selectStep(edgeBackTo) : null}
            backLabel={steps.find(s => s.tempId === edgeBackTo)?.stepName ?? ''}
          />
        )}
      </div>

      {menu && <CanvasContextMenu anchor={menu.anchor} title={menuTitle} items={menuItems()} onClose={closeMenu} />}


      <Modal {...modalProps} />
    </div>
  )
}

// Wrap with provider
export default function WorkflowBuilder({ embedded = false, onProblemsChange = null, runOverlay = null, toolbarSlot = null, canvasTop = null }) {
  return (
    <ReactFlowProvider>
      <WorkflowBuilderInner embedded={embedded} onProblemsChange={onProblemsChange} runOverlay={runOverlay} toolbarSlot={toolbarSlot} canvasTop={canvasTop} />
    </ReactFlowProvider>
  )
}
