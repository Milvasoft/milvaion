import { useState, useEffect, useCallback, useRef, useMemo } from 'react'
import { useParams, useNavigate, Link } from 'react-router-dom'
import jobService from '../../services/jobService'
import workerService from '../../services/workerService'
import Icon from '../../components/Icon'
import CronExpressionInput from '../../components/CronExpressionInput'
import JsonStringConverter from '../../components/JsonStringConverter'
import JsonEditor from '../../components/JsonEditor'
import JobDataPanel from '../../components/JobDataForm'
import TimeZonePicker from '../../components/TimeZonePicker'
import DateTimePicker from '../../components/DateTimePicker'
import { toLocalDateTimeInput, localDateTimeInputToIso } from '../../utils/dateUtils'
import calendarService from '../../services/calendarService'
import { MISSED_RUN_POLICIES } from '../../utils/timeZones'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { getWorkerLanguage } from '../../utils/workerLanguage'
import { reportToTour, setTourRequirements } from '../../utils/tour'
import JobFormNav from './JobFormNav'
import JobFormSummary from './JobFormSummary'
import JobFormSchedulePreview from './JobFormSchedulePreview'
import { SECTION_IDS, changedFields, sectionStatuses } from './jobFormSections'
import { describeCron, formatList } from '../../i18n/format'
import './JobForm.css'
import { useTranslation, Trans } from 'react-i18next'
import { t as translate } from '../../i18n'

// " [Python]" after a worker's name in the worker picker, when its language is known.
const languageTag = (worker) => {
  const language = getWorkerLanguage(worker.metadata)

  return language ? ` [${language.label}]` : ''
}
import { SkeletonForm } from '../../components/Skeleton'

// Helper function to generate example JSON from JSON Schema
function generateExampleFromSchema(schema) {
  if (typeof schema === 'string') {
    try {
      schema = JSON.parse(schema)
    } catch {
      return {}
    }
  }

  if (!schema || !schema.properties) return {}

  const example = {}
  const properties = schema.properties

  for (const [key, prop] of Object.entries(properties)) {
    if (prop.default !== undefined) {
      example[key] = prop.default
    } else if (prop.enum && prop.enum.length > 0) {
      example[key] = prop.enum[0]
    } else {
      switch (prop.type) {
        case 'string':
          if (prop.format === 'date-time') {
            example[key] = new Date().toISOString()
          } else if (prop.format === 'date') {
            example[key] = new Date().toISOString().split('T')[0]
          } else if (prop.format === 'email') {
            example[key] = 'example@email.com'
          } else if (prop.format === 'uri') {
            example[key] = 'https://example.com'
          } else {
            example[key] = prop.description ? `<${key}>` : ''
          }
          break
        case 'integer':
        case 'number':
          example[key] = 0
          break
        case 'boolean':
          example[key] = false
          break
        case 'array':
          example[key] = []
          break
        case 'object':
          example[key] = prop.properties ? generateExampleFromSchema(prop) : {}
          break
        default:
          example[key] = null
      }
    }
  }

  return example
}

import PropTypes from 'prop-types'
import Select from '../../components/Select'
import InfoTip from '../../components/InfoTip'
import RateLimitUses from '../../components/RateLimitUses'
import Modal from '../../components/Modal'
import { useModal } from '../../hooks/useModal'
import useDataChanged from '../../hooks/useDataChanged'

function SchemaViewer({ schema }) {
  const { t } = useTranslation('jobs')
  const [expanded, setExpanded] = useState(false)

  let parsedSchema = schema
  if (typeof schema === 'string') {
    try {
      parsedSchema = JSON.parse(schema)
    } catch {
      return <div className="schema-error">{t('schema.invalid')}</div>
    }
  }

  if (!parsedSchema || !parsedSchema.properties) {
    return <div className="schema-empty">{t('schema.none')}</div>
  }

  const properties = parsedSchema.properties
  const required = parsedSchema.required || []

  return (
    <div className="schema-viewer">
      <div className="schema-properties">
        {Object.entries(properties).map(([key, prop]) => (
          <div key={key} className="schema-property">
            <div className="property-header">
              <span className="property-name">{key}</span>
              <span className={`property-type type-${prop.type}`}>{prop.type}</span>
              {required.includes(key) && <span className="property-required">{t('schema.required')}</span>}
              {prop.enum && <span className="property-enum">enum</span>}
            </div>
            {prop.description && (
              <div className="property-description">{prop.description}</div>
            )}
            {prop.enum && (
              <div className="property-enum-values">
                {t('schema.values', { values: prop.enum.join(' | ') })}
              </div>
            )}
            {prop.default !== undefined && (
              <div className="property-default">
                {t('schema.default')} <code>{JSON.stringify(prop.default)}</code>
              </div>
            )}
          </div>
        ))}
      </div>
      <button
        type="button"
        className="schema-toggle"
        onClick={() => setExpanded(!expanded)}
      >
        {expanded ? t('schema.hideRaw') : t('schema.showRaw')}
      </button>
      {expanded && (
        <pre className="schema-raw">{JSON.stringify(parsedSchema, null, 2)}</pre>
      )}
    </div>
  )
}

SchemaViewer.propTypes = {
  schema: PropTypes.oneOfType([PropTypes.string, PropTypes.object])
}

function JobForm() {
  const { t } = useTranslation('jobs')
  const { t: tx } = useTranslation('executionControl')
  const { modalProps, showModal } = useModal()
  const { id } = useParams()
  const navigate = useNavigate()
  const isEditMode = !!id

  const [formData, setFormData] = useState({
    displayName: '',
    workerId: '',
    selectedJobName: '',
    cronExpression: '',
    executeAt: '',
    description: '',
    jobData: '{}',
    isActive: true,
    concurrentExecutionPolicy: 0, // 0=Skip, 1=Queue, 2=GroupRoundRobin, 3=CancelInProgress, 4=CancelNewest
    concurrencyKey: '',
    maxConcurrentRuns: '',
    concurrencyGroup: '',
    rateLimits: [],
    tags: [], // Tag array
    zombieTimeoutMinutes: '',
    executionTimeoutSeconds: '',
    // Scheduling
    timeZoneId: 'UTC',
    missedRunPolicy: 1, // 0=Skip, 1=RunOnce (default), 2=RunAll
    maxCatchUpRuns: 10,
    priority: 0,
    exclusionCalendarIds: [],
    // Auto-disable settings
    autoDisableSettings: {
      enabled: true,
      threshold: '',
      failureWindowMinutes: ''
    },
    // External job info (read-only)
    externalJobInfo: null
  })

  // Check if this is an external job (fields are restricted)
  const isExternalJob = !!formData.externalJobInfo
  const localZone = useMemo(() => Intl.DateTimeFormat().resolvedOptions().timeZone || t('form.browserTime'), [t])
  const executeAtIso = localDateTimeInputToIso(formData.executeAt)

  const [scheduleType, setScheduleType] = useState('cron') // 'cron' or 'once'
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState(null)
  const [workers, setWorkers] = useState([])
  const [selectedWorker, setSelectedWorker] = useState(null)
  const [tagInput, setTagInput] = useState('') // Input for new tag
  const [calendars, setCalendars] = useState([])
  // Section the navigator highlights, and what the header shows about the saved job.
  const [activeSection, setActiveSection] = useState(SECTION_IDS[0])
  const [jobMeta, setJobMeta] = useState({ displayName: '', versionCount: 0 })

  useEffect(() => {
    // Calendars are optional; a user without the calendar list permission simply sees none.
    calendarService.getAll()
      .then(response => setCalendars(response?.data?.data || response?.data || []))
      .catch(() => setCalendars([]))
  }, [])

  const toggleCalendar = (calendarId) => {
    setFormData(prev => ({
      ...prev,
      exclusionCalendarIds: prev.exclusionCalendarIds.includes(calendarId)
        ? prev.exclusionCalendarIds.filter(id => id !== calendarId)
        : [...prev.exclusionCalendarIds, calendarId]
    }))
  }

  // Formun sunucudan gelen hali. Kirlilik bununla karşılaştırılarak bulunuyor;
  // her alana ayrı "değişti" bayrağı koymak, iç içe autoDisableSettings gibi
  // alanlarda kaçak veriyordu.
  const pristineRef = useRef(null)
  const [savedJustNow, setSavedJustNow] = useState(false)

  const isDirty = useMemo(() => {
    if (!isEditMode || pristineRef.current === null || savedJustNow) return false

    return JSON.stringify(formData) !== pristineRef.current
  }, [formData, isEditMode, savedJustNow])

  // Sekmeyi kapatma ya da adres çubuğuyla gitme. Router içi gezinme bunu
  // yakalamıyor, onu handleCancel üstleniyor.
  useEffect(() => {
    if (!isDirty) return

    const warn = (event) => {
      event.preventDefault()
      event.returnValue = ''
    }

    window.addEventListener('beforeunload', warn)

    return () => window.removeEventListener('beforeunload', warn)
  }, [isDirty])

  const loadWorkers = useCallback(async () => {
    try {
      const response = await workerService.getAll()

      let workerData = []
      if (Array.isArray(response.data)) {
        workerData = response.data
      } else if (response.data && response.data.isSuccess && response.data.data) {
        workerData = response.data.data
      }

      // Filter: Only active workers AND exclude external workers (Quartz/Hangfire)
      const activeInternalWorkers = workerData.filter(w =>
        w.status === 'Active' && !w.metadata?.isExternal
      )
      setWorkers(activeInternalWorkers)
      return activeInternalWorkers
    } catch (err) {
      console.error('Failed to load workers:', err)
      setError(getApiErrorMessage(err, translate('jobs:form.loadWorkersFailed')))
      return []
    }
  }, [])

  const loadJob = useCallback(async ({ silent = false } = {}) => {
    try {
      if (!silent) setLoading(true)
      const response = await jobService.getById(id)
      const data = response.data

      const nextForm = {
        displayName: data.displayName || '',
        workerId: data.workerId || '',
        selectedJobName: data.jobType || '',
        cronExpression: data.cronExpression || '',
        executeAt: toLocalDateTimeInput(data.executeAt),
        description: data.description || '',
        jobData: data.jobData ? JSON.stringify(JSON.parse(data.jobData), null, 2) : '{}',
        isActive: data.isActive,
        concurrentExecutionPolicy: data.concurrentExecutionPolicy ?? 0,
        concurrencyKey: data.concurrencyKey || '',
        maxConcurrentRuns: data.maxConcurrentRuns ?? '',
        concurrencyGroup: data.concurrencyGroup || '',
        rateLimits: data.rateLimits || [],
        tags: data.tags ? data.tags.split(',').map(tag => tag.trim()).filter(tag => tag) : [], // Split by comma
        zombieTimeoutMinutes: data.zombieTimeoutMinutes || '',
        executionTimeoutSeconds: data.executionTimeoutSeconds || '',
        timeZoneId: data.timeZoneId || 'UTC',
        missedRunPolicy: MISSED_RUN_POLICIES.find(p => p.value === data.missedRunPolicy || p.key === data.missedRunPolicy)?.value ?? 1,
        maxCatchUpRuns: data.maxCatchUpRuns || 10,
        priority: data.priority ?? 0,
        exclusionCalendarIds: data.exclusionCalendarIds || [],
        autoDisableSettings: {
          enabled: data.autoDisableSettings?.enabled ?? true,
          threshold: data.autoDisableSettings?.threshold || '',
          failureWindowMinutes: data.autoDisableSettings?.failureWindowMinutes || ''
        },
        externalJobInfo: data.externalJobInfo || null
      }

      setFormData(nextForm)
      setJobMeta({ displayName: data.displayName || '', versionCount: data.jobVersions?.length || 0 })

      setScheduleType(data.cronExpression ? 'cron' : 'once')

      // Kirlilik karşılaştırmasının başlangıç noktası. Sunucudan gelen hali
      // saklamazsak "değişti mi" sorusunun cevabı yok.
      pristineRef.current = JSON.stringify(nextForm)
    } catch (err) {
      setError(getApiErrorMessage(err, translate('jobs:form.loadFailed')))
      console.error(err)
    } finally {
      setLoading(false)
    }
  }, [id])

  useDataChanged(() => { if (isEditMode && !isDirty) loadJob({ silent: true }) })

  useEffect(() => {
    const initializeForm = async () => {
      await loadWorkers()
      if (isEditMode) {
        await loadJob()
      }
    }
    initializeForm()
  }, [isEditMode, loadWorkers, loadJob])

  // Highlights the section nearest the top of the screen as the form scrolls.
  useEffect(() => {
    if (loading || typeof IntersectionObserver === 'undefined') return

    const elements = SECTION_IDS.map(sectionId => document.getElementById(`jf-${sectionId}`)).filter(Boolean)
    if (elements.length === 0) return

    const observer = new IntersectionObserver((entries) => {
      const visible = entries.filter(entry => entry.isIntersecting)
        .sort((a, b) => a.boundingClientRect.top - b.boundingClientRect.top)

      if (visible.length > 0) setActiveSection(visible[0].target.dataset.section)
    }, { rootMargin: '-80px 0px -55% 0px' })

    elements.forEach(element => observer.observe(element))

    return () => observer.disconnect()
  }, [loading])

  const handleWorkerChange = (e) => {
    const workerId = e.target.value
    const worker = workers.find(w => w.workerId === workerId)
    setSelectedWorker(worker)
    setFormData(prev => ({
      ...prev,
      workerId,
      selectedJobName: '' // Reset job selection
    }))

    // Auto-select if only one job type
    if (worker && worker.jobNames && worker.jobNames.length === 1) {
      setFormData(prev => ({
        ...prev,
        selectedJobName: worker.jobNames[0]
      }))
    }
  }

  // When workers are loaded and we have a workerId in formData, set the selected worker
  useEffect(() => {
    if (workers.length > 0 && formData.workerId && !selectedWorker) {
      const worker = workers.find(w => w.workerId === formData.workerId)
      if (worker) {
        setSelectedWorker(worker)
      }
    }
  }, [workers, formData.workerId, selectedWorker])

  const handleChange = (e) => {
    const { name, value, type, checked } = e.target
    setFormData((prev) => ({
      ...prev,
      [name]: type === 'checkbox' ? checked : value,
    }))
  }

  const handleAutoDisableChange = (e) => {
    const { name, value, type, checked } = e.target
    setFormData((prev) => ({
      ...prev,
      autoDisableSettings: {
        ...prev.autoDisableSettings,
        [name]: type === 'checkbox' ? checked : value
      }
    }))
  }

  const handleAddTag = (e) => {
    if (e.key === 'Enter' || e.type === 'click') {
      e.preventDefault()
      const tag = tagInput.trim()
      if (tag && !formData.tags.includes(tag)) {
        setFormData(prev => ({
          ...prev,
          tags: [...prev.tags, tag]
        }))
        setTagInput('')
      }
    }
  }

  const handleRemoveTag = (tagToRemove) => {
    setFormData(prev => ({
      ...prev,
      tags: prev.tags.filter(tag => tag !== tagToRemove)
    }))
  }

  const handleSubmit = async (e) => {
    e.preventDefault()
    setError(null)

    // Validate JSON
    try {
      JSON.parse(formData.jobData)
    } catch {
      setError(t('form.invalidJson'))
      return
    }

    try {
      setLoading(true)

      const payload = {
        displayName: formData.displayName,
        workerId: formData.workerId,
        selectedJobName: formData.selectedJobName,
        description: formData.description,
        jobData: formData.jobData,
        isActive: formData.isActive,
        concurrentExecutionPolicy: parseInt(formData.concurrentExecutionPolicy),
        concurrencyKey: formData.concurrencyKey.trim() || null,
        maxConcurrentRuns: formData.maxConcurrentRuns === '' ? null : parseInt(formData.maxConcurrentRuns),
        concurrencyGroup: formData.concurrencyGroup.trim() || null,
        rateLimits: (formData.rateLimits || []).filter(r => r.name?.trim()).map(r => ({ name: r.name.trim().toLowerCase(), key: r.key?.trim() || null, units: r.units || 1 })),
        tags: formData.tags.join(','), // Join tags with comma
        zombieTimeoutMinutes: formData.zombieTimeoutMinutes ? parseInt(formData.zombieTimeoutMinutes) : null,
        executionTimeoutSeconds: formData.executionTimeoutSeconds ? parseInt(formData.executionTimeoutSeconds) : null,
        timeZoneId: formData.timeZoneId || 'UTC',
        missedRunPolicy: parseInt(formData.missedRunPolicy),
        maxCatchUpRuns: parseInt(formData.maxCatchUpRuns) || 10,
        priority: parseInt(formData.priority),
        exclusionCalendarIds: formData.exclusionCalendarIds,
        autoDisableSettings: {
          enabled: formData.autoDisableSettings.enabled,
          threshold: formData.autoDisableSettings.threshold ? parseInt(formData.autoDisableSettings.threshold) : null,
          failureWindowMinutes: formData.autoDisableSettings.failureWindowMinutes ? parseInt(formData.autoDisableSettings.failureWindowMinutes) : null
        }
      }

      if (scheduleType === 'cron') {
        payload.cronExpression = formData.cronExpression
      } else {
        payload.executeAt = localDateTimeInputToIso(formData.executeAt)
        // Switching a recurring job to one-time clears its cron expression, or the cron would keep winning.
        if (isEditMode) payload.cronExpression = null
      }

      const response = isEditMode
        ? await jobService.update(id, payload)
        : await jobService.create(payload)

      if (response && response.isSuccess === false) {
        const messages = response.messages
        if (Array.isArray(messages) && messages.length > 0) {
          setError(messages.map(m => m.message).join(' '))
        } else {
          setError(t('form.saveFailed'))
        }
        return
      }

      // Kayıt başarılı; ayrılma uyarısı artık çıkmamalı.
      setSavedJustNow(true)
      reportToTour('job saved')

      navigate(isEditMode ? `/jobs/${id}` : '/jobs')
    } catch (err) {
      setError(err.response?.data?.message || t('form.saveFailed'))
      console.error(err)
    } finally {
      setLoading(false)
    }
  }

  const handleCancel = async () => {
    if (isDirty && !await showModal({ type: 'warning', title: t('form.leaveTitle'), message: t('form.leaveConfirm'), confirmText: t('form.leave'), showCancel: true })) return

    navigate(isEditMode ? `/jobs/${id}` : '/jobs')
  }

  // ----- Section navigator, live summary and save bar (2026-12 layout) -----

  let cronValid = false
  if (formData.cronExpression) {
    try {
      describeCron(formData.cronExpression)
      cronValid = true
    } catch {
      cronValid = false
    }
  }

  const statuses = sectionStatuses({ formData, scheduleType, isExternalJob, cronValid })

  const sections = SECTION_IDS.map(sectionId => ({
    id: sectionId,
    label: t(`jobForm2:nav.${sectionId}`),
    status: statuses[sectionId],
  }))

  const invalidSections = sections.filter(section => section.status === 'error')
  const incompleteSections = sections.filter(section => section.status === 'todo')

  // The guided tour does not point at Save while a section would stop it. One text, so the effect runs only on a change.
  const saveProblems = [
    ...invalidSections.map(section => `${section.label}: ${t('jobForm2:saveBar.invalid', { count: 1 })}`),
    ...incompleteSections.map(section => `${section.label}: ${t('jobForm2:saveBar.incomplete', { count: 1 })}`),
  ].join('\n')

  useEffect(() => {
    setTourRequirements('jobs', saveProblems ? saveProblems.split('\n') : [])
    return () => setTourRequirements('jobs', [])
  }, [saveProblems])

  const fieldLabels = {
    displayName: t('form.fields.displayName'),
    description: t('common:fields.description'),
    tags: t('common:fields.tags'),
    workerId: t('filters.worker'),
    selectedJobName: t('fields.jobType'),
    cronExpression: t('form.fields.cron'),
    executeAt: t('fields.executeAt'),
    jobData: t('jobView:cards.jobData'),
    isActive: t('form.fields.activeStatus'),
    concurrentExecutionPolicy: t('list.concurrentPolicy'),
    zombieTimeoutMinutes: t('fields.zombieTimeout'),
    executionTimeoutSeconds: t('fields.executionTimeout'),
    timeZoneId: t('fields.timeZone'),
    missedRunPolicy: t('fields.missedRuns'),
    maxCatchUpRuns: t('form.fields.maxCatchUp'),
    priority: t('fields.priority'),
    exclusionCalendarIds: t('fields.exclusionCalendars'),
    autoDisableSettings: t('autoDisable.sectionTitle'),
  }

  const changed = isDirty
    ? changedFields(pristineRef.current, formData).filter(key => fieldLabels[key]).map(key => fieldLabels[key])
    : []

  const selectedCalendarNames = calendars
    .filter(calendar => formData.exclusionCalendarIds.includes(calendar.id))
    .map(calendar => calendar.name)

  const scrollToSection = (sectionId) => {
    setActiveSection(sectionId)
    document.getElementById(`jf-${sectionId}`)?.scrollIntoView({ behavior: 'smooth', block: 'start' })
  }

  const saveLabel = loading
    ? <><Icon name="schedule" size={18} />{t('common:state.saving')}</>
    : isEditMode
      ? <><Icon name="save" size={18} />{t('form.update')}</>
      : <><Icon name="add" size={18} />{t('form.createButton')}</>

  const externalLabel = isExternalJob && <span className="jf-lock">{t('form.managedExternally')}</span>

  if (loading && isEditMode) {
    return (
      <div className="page job-form-container jf">
      <Modal {...modalProps} />
        <div className="page-header">
          <h1><Icon name="edit" size={28} /> {t('form.editTitle')}</h1>
        </div>
        <SkeletonForm fields={7} />
      </div>
    )
  }

  const jobSchema = selectedWorker && formData.selectedJobName
    ? selectedWorker.jobDataDefinitions?.[formData.selectedJobName]
    : null

  return (
    <div className="page job-form-container jf">
      {/* Header */}
      <div className="jf-header">
        <Link to={isEditMode ? `/jobs/${id}` : '/jobs'} className="jf-back" title={isEditMode ? t('form.backToDetail') : t('detail.back')}>
          <Icon name="arrow_back" size={20} />
        </Link>
        <div className="jf-ico"><Icon name={isEditMode ? 'edit' : 'add'} size={22} /></div>
        <div className="jf-title">
          <h1>
            <span className="jf-name">{isEditMode ? t('form.editTitle') : t('list.create')}</span>
            {isExternalJob && (
              <span className="jf-badge is-accent" title={t('badges.externalManagedTitle')}>
                <Icon name="cloud_sync" size={13} />{t('badges.externalJob')}
              </span>
            )}
          </h1>
          <div className="jf-meta">
            <span>{isEditMode ? t('form.editSubtitle') : t('form.createSubtitle')}</span>
            {isEditMode && jobMeta.displayName && <span><Icon name="work" size={14} /><b>{jobMeta.displayName}</b></span>}
            {isEditMode && jobMeta.versionCount > 0 && <span><Icon name="history" size={14} />{t('versions.count', { count: jobMeta.versionCount })}</span>}
          </div>
        </div>
        <div className="jf-actions">
          {isDirty && (
            <span className="jf-dirty" title={t('form.unsavedTitle')}>
              <span className="jf-dirty-dot" />
              {t('form.unsaved')}
            </span>
          )}
          <button type="button" onClick={handleCancel} className="btn btn-secondary">
            <Icon name="close" size={18} />
            {t('common:actions.cancel')}
          </button>
          <button type="submit" disabled={loading} className="btn btn-primary" form="job-form">
            {saveLabel}
          </button>
        </div>
      </div>

      {error && <div className="jf-error" role="alert"><Icon name="error" size={18} />{error}</div>}

      {/* External Job Warning Banner */}
      {isExternalJob && (
        <div className="jf-external">
          <Icon name="cloud_sync" size={22} />
          <div>
            <h3>{t('badges.externalJob')}</h3>
            <p>{t('form.externalWarning', { id: formData.externalJobInfo?.externalJobId })}</p>
          </div>
        </div>
      )}

      <div className="jf-layout">
        <JobFormNav sections={sections} activeId={activeSection} onSelect={scrollToSection} />

        <form onSubmit={handleSubmit} className="jf-main" id="job-form" data-tour-scope="jobs.form">
          {/* Basics */}
          <section className="jf-card jf-sec" id="jf-basic" data-section="basic">
            <div className="jf-card-h">
              <h3><Icon name="badge" size={18} />{t('form.sections.basic')}</h3>
            </div>
            <div className="jf-card-b">
              <div className="jf-grid jf-g2">
                <div className="form-group">
                  <label htmlFor="displayName">
                    {t('form.fields.displayName')} <span className="required">*</span>
                  </label>
                  <input
                    type="text"
                    id="displayName"
                    name="displayName"
                    value={formData.displayName}
                    onChange={handleChange}
                    required
                    placeholder={t('form.placeholders.displayName')}
                  />
                  <small>{t('form.hints.displayName')}</small>
                </div>

                <div className="form-group">
                  <label htmlFor="tags">{t('common:fields.tags')}</label>
                  <div className="jf-tag-input">
                    <input
                      type="text"
                      id="tags"
                      value={tagInput}
                      onChange={(e) => setTagInput(e.target.value)}
                      onKeyDown={handleAddTag}
                      placeholder={t('form.placeholders.tag')}
                    />
                    <button type="button" onClick={handleAddTag} className="btn btn-sm btn-secondary">
                      {t('common:actions.add')}
                    </button>
                  </div>
                  {formData.tags.length > 0 && (
                    <div className="jf-tags jf-tags--edit">
                      {formData.tags.map((tag, index) => (
                        <span key={index} className="jf-tag">
                          {tag}
                          <button
                            type="button"
                            onClick={() => handleRemoveTag(tag)}
                            className="jf-tag-remove"
                            title={t('form.removeTag')}
                            aria-label={t('form.removeTag')}
                          >
                            ×
                          </button>
                        </span>
                      ))}
                    </div>
                  )}
                  <small>{t('form.hints.tags')}</small>
                </div>

                <div className="form-group jf-span">
                  <label htmlFor="description">{t('common:fields.description')}</label>
                  <textarea
                    id="description"
                    name="description"
                    value={formData.description}
                    onChange={handleChange}
                    rows="3"
                    placeholder={t('form.placeholders.description')}
                  />
                </div>

                <div className="form-group jf-span">
                  <div className="jf-switch-row">
                    <div>
                      <span className="jf-label">{t('form.fields.activeStatus')}</span>
                      <small>{t('form.hints.active')}</small>
                    </div>
                    <div className="jf-switch-wrap">
                      <input
                        type="checkbox"
                        name="isActive"
                        checked={formData.isActive}
                        onChange={handleChange}
                        id="isActive"
                        className="jf-switch-input"
                        disabled={isExternalJob}
                        title={isExternalJob ? t('form.titles.externalActive') : ''}
                      />
                      <label htmlFor="isActive" className={`jf-switch ${isExternalJob ? 'is-disabled' : ''}`}>
                        <span className="jf-switch-slider"></span>
                      </label>
                      <span className="jf-switch-status">
                        {formData.isActive ? t('common:values.active') : t('common:values.inactive')}
                        {isExternalJob && ` ${t('form.externalSuffix')}`}
                      </span>
                    </div>
                  </div>
                </div>
              </div>
            </div>
          </section>

          {/* Worker & Job Type */}
          <section className={`jf-card jf-sec ${isExternalJob || isEditMode ? 'is-locked' : ''}`} id="jf-worker" data-section="worker">
            <div className="jf-card-h">
              <h3><Icon name="engineering" size={18} />{t('form.sections.worker')}</h3>
              {isExternalJob && externalLabel}
              {!isExternalJob && isEditMode && <span className="jf-lock"><Icon name="lock" size={12} />{t('form.cannotChange')}</span>}
            </div>
            <div className="jf-card-b">
              <div className="jf-grid jf-g2">
                <div className="form-group">
                  <label htmlFor="workerId">
                    {t('filters.worker')} <span className="required">*</span>
                  </label>
                  <Select
                    id="workerId"
                    name="workerId"
                    value={formData.workerId}
                    onChange={handleWorkerChange}
                    required
                    disabled={isExternalJob || isEditMode}
                    title={isExternalJob ? t('form.titles.externalWorker') : isEditMode ? t('form.titles.workerLocked') : ''}
                  >
                    <option value="">{t('form.placeholders.worker')}</option>
                    {workers.map(worker => (
                      <option key={worker.workerId} value={worker.workerId}>
                        {worker.displayName}{languageTag(worker)} {t('form.capacity', { current: worker.currentJobs, max: worker.maxParallelJobsPerWorker || '∞' })}
                      </option>
                    ))}
                  </Select>
                  <small>{t('form.hints.worker')}</small>
                </div>

                <div className="form-group">
                  <label htmlFor="selectedJobName">
                    {t('fields.jobType')} <span className="required">*</span>
                  </label>
                  <Select
                    id="selectedJobName"
                    name="selectedJobName"
                    value={formData.selectedJobName}
                    onChange={handleChange}
                    required
                    disabled={!selectedWorker || isExternalJob || isEditMode}
                    title={isExternalJob ? t('form.titles.externalJobType') : isEditMode ? t('form.titles.jobTypeLocked') : ''}
                  >
                    <option value="">
                      {!selectedWorker ? t('form.placeholders.workerFirst') : t('form.placeholders.jobType')}
                    </option>
                    {selectedWorker?.jobNames?.map(jobName => (
                      <option key={jobName} value={jobName}>
                        {jobName}
                      </option>
                    ))}
                  </Select>
                  <small>
                    {selectedWorker
                      ? t('form.hints.jobTypesFor', { name: selectedWorker.displayName })
                      : t('form.hints.jobTypesLater')}
                  </small>
                </div>
              </div>
            </div>
          </section>

          {/* Job Data */}
          <section className={`jf-card jf-sec ${isExternalJob ? 'is-locked' : ''}`} id="jf-jobData" data-section="jobData">
            <div className="jf-card-h">
              <h3>
                <Icon name="data_object" size={18} />{t('form.sections.jobData')}
                {jobSchema && <small>{t('jobForm2:sections.schemaFor', { name: formData.selectedJobName })}</small>}
              </h3>
              {externalLabel}
            </div>
            <div className="jf-card-b">
              <JobDataPanel
                schema={jobSchema}
                value={formData.jobData}
                onChange={(jobData) => setFormData(prev => ({ ...prev, jobData }))}
                disabled={isExternalJob}
                jobName={formData.selectedJobName}
                jsonView={(
                  <>
                  <div className="form-group">
                    <JsonEditor
                      name="jobData"
                      value={formData.jobData}
                      onChange={handleChange}
                      rows={10}
                      placeholder='{"key": "value"}'
                      hint={t('form.hints.jobData', { secretRef: '{{secret:name}}' })}
                      disabled={isExternalJob}
                    />
                  </div>

                  {/* Show Job Data Schema if available */}
                  {jobSchema && (
                    <div className="job-data-schema">
                      <div className="schema-header">
                        <Icon name="info" size={18} />
                        <span><Trans t={t} i18nKey="schema.expectedFor" values={{ name: formData.selectedJobName }} components={{ b: <strong /> }} /></span>
                        <button
                          type="button"
                          className="btn btn-sm btn-secondary"
                          onClick={() => {
                            try {
                              const schema = JSON.parse(jobSchema)
                              // Generate example from schema
                              const example = generateExampleFromSchema(schema)
                              setFormData(prev => ({
                                ...prev,
                                jobData: JSON.stringify(example, null, 2)
                              }))
                            } catch (e) {
                              console.error('Failed to generate example:', e)
                            }
                          }}
                          title={t('schema.generateTitle')}
                        >
                          <Icon name="auto_fix_high" size={16} />
                          {t('schema.generate')}
                        </button>
                      </div>
                      <div className="schema-content">
                        <SchemaViewer schema={jobSchema} />
                      </div>
                    </div>
                  )}
                  </>
                )}
              />
            </div>
          </section>

          {/* Schedule */}
          <section className={`jf-card jf-sec ${isExternalJob ? 'is-locked' : ''}`} id="jf-schedule" data-section="schedule">
            <div className="jf-card-h">
              <h3><Icon name="schedule" size={18} />{t('filters.schedule')}</h3>
              {externalLabel}
            </div>
            <div className="jf-card-b jf-stack">
              <div className="form-group">
                <span className="jf-label">
                  {t('fields.scheduleType')} <span className="required">*</span>
                </span>
                <div className="jf-choice" role="radiogroup" aria-label={t('fields.scheduleType')}>
                  <label className={`jf-choice-item ${isExternalJob ? 'is-disabled' : ''}`}>
                    <input
                      type="radio"
                      value="cron"
                      checked={scheduleType === 'cron'}
                      onChange={(e) => setScheduleType(e.target.value)}
                      disabled={isExternalJob}
                    />
                    <b><Icon name="refresh" size={16} />{t('form.recurringCron')}</b>
                    <small>{t('jobForm2:schedule.recurringHint')}</small>
                  </label>
                  <label className={`jf-choice-item ${isExternalJob ? 'is-disabled' : ''}`}>
                    <input
                      type="radio"
                      value="once"
                      checked={scheduleType === 'once'}
                      onChange={(e) => setScheduleType(e.target.value)}
                      disabled={isExternalJob}
                    />
                    <b><Icon name="event" size={16} />{t('filters.oneTime')}</b>
                    <small>{t('jobForm2:schedule.onceHint')}</small>
                  </label>
                </div>
              </div>

              {scheduleType === 'cron' ? (
                <div className="jf-grid jf-g2">
                  <div className="form-group">
                    <label htmlFor="cronExpression">
                      {t('form.fields.cron')} <span className="required">*</span>
                    </label>
                    <CronExpressionInput
                      value={formData.cronExpression}
                      onChange={handleChange}
                      required={scheduleType === 'cron'}
                      disabled={isExternalJob}
                    />
                  </div>

                  <div className="form-group">
                    <label htmlFor="timeZoneId">{t('fields.timeZone')}</label>
                    <TimeZonePicker
                      id="timeZoneId"
                      value={formData.timeZoneId}
                      onChange={(zone) => setFormData(prev => ({ ...prev, timeZoneId: zone }))}
                      disabled={isExternalJob}
                    />
                    <small>
                      {t('form.hints.timeZone')}
                    </small>
                  </div>
                </div>
              ) : (
                <div className="form-group">
                  <label htmlFor="executeAt">
                    {t('fields.executeAt')} <span className="required">*</span>
                  </label>
                  <DateTimePicker
                    id="executeAt"
                    name="executeAt"
                    value={formData.executeAt}
                    onChange={handleChange}
                    disabled={isExternalJob}
                  />
                  <small>
                    {t('form.hints.localTime', { zone: localZone })}
                    {executeAtIso && <> {t('form.hints.runsAtUtc', { time: executeAtIso.slice(0, 16).replace('T', ' ') })}</>}
                  </small>
                </div>
              )}

              <JobFormSchedulePreview
                scheduleType={scheduleType}
                cronExpression={formData.cronExpression}
                timeZoneId={formData.timeZoneId}
                executeAtIso={executeAtIso}
                calendarNames={selectedCalendarNames}
              />
            </div>
          </section>

          {/* Reliability */}
          <section className="jf-card jf-sec" id="jf-reliability" data-section="reliability">
            <div className="jf-card-h">
              <h3><Icon name="verified_user" size={18} />{t('jobForm2:nav.reliability')}</h3>
              {statuses.reliability === 'error' && <span className="jf-badge is-bad">{t('jobForm2:status.error')}</span>}
              {isExternalJob && <span className="jf-lock">{t('form.someManagedExternally')}</span>}
            </div>
            <div className="jf-card-b">
              <div className="jf-grid jf-g3">
                <div className="form-group">
                  <label htmlFor="executionTimeoutSeconds">
                    {t('form.fields.executionTimeout')}
                  </label>
                  <input
                    type="number"
                    id="executionTimeoutSeconds"
                    name="executionTimeoutSeconds"
                    value={formData.executionTimeoutSeconds}
                    onChange={handleChange}
                    min="1"
                    max="86400"
                    placeholder={t('form.placeholders.executionTimeout')}
                    disabled={isExternalJob}
                    title={isExternalJob ? t('form.titles.externalTimeout') : ''}
                  />
                  <small>{t('form.hints.executionTimeout')}</small>
                </div>

                <div className="form-group">
                  <label htmlFor="zombieTimeoutMinutes">
                    {t('form.fields.zombieTimeout')}
                  </label>
                  <input
                    type="number"
                    id="zombieTimeoutMinutes"
                    name="zombieTimeoutMinutes"
                    value={formData.zombieTimeoutMinutes}
                    onChange={handleChange}
                    min="1"
                    max="1440"
                    placeholder={t('form.placeholders.zombieTimeout')}
                  />
                  <small>{t('form.hints.zombieTimeout')}</small>
                </div>

                <div className="form-group">
                  <label htmlFor="concurrentExecutionPolicy">
                    {t('list.concurrentPolicy')}
                  </label>
                  <Select
                    id="concurrentExecutionPolicy"
                    name="concurrentExecutionPolicy"
                    value={formData.concurrentExecutionPolicy}
                    onChange={handleChange}
                    disabled={isExternalJob}
                    title={isExternalJob ? t('form.titles.externalConcurrency') : ''}
                  >
                    <option value={0}>
                      🚫 {t('policy.skip')}
                    </option>
                    <option value={1}>
                      ⏳ {t('policy.queue')}
                    </option>
                    <option value={2}>{tx('policies.groupRoundRobin')}</option>
                    <option value={3}>{tx('policies.cancelInProgress')}</option>
                    <option value={4}>{tx('policies.cancelNewest')}</option>
                  </Select>
                  <small>{t('form.hints.concurrency')}</small>
                </div>

                <div className="form-group">
                  <label htmlFor="concurrencyKey">
                    <InfoTip text={tx('concurrency.keyHint', { example: '{{input.customerId}}' })} />{tx('concurrency.key')}
                  </label>
                  <input
                    type="text"
                    id="concurrencyKey"
                    name="concurrencyKey"
                    value={formData.concurrencyKey}
                    onChange={handleChange}
                    maxLength={500}
                    placeholder="{{input.customerId}}"
                    disabled={isExternalJob}
                  />
                </div>

                <div className="form-group">
                  <label htmlFor="maxConcurrentRuns">
                    <InfoTip text={tx('concurrency.maxRunsHint')} />{tx('concurrency.maxRuns')}
                  </label>
                  <input
                    type="number"
                    id="maxConcurrentRuns"
                    name="maxConcurrentRuns"
                    value={formData.maxConcurrentRuns}
                    onChange={handleChange}
                    min="1"
                    max="10000"
                    placeholder="1"
                    disabled={isExternalJob}
                  />
                </div>

                <div className="form-group">
                  <label htmlFor="concurrencyGroup">
                    <InfoTip text={tx('concurrency.groupHint')} />{tx('concurrency.group')}
                  </label>
                  <input
                    type="text"
                    id="concurrencyGroup"
                    name="concurrencyGroup"
                    value={formData.concurrencyGroup}
                    onChange={handleChange}
                    maxLength={100}
                    placeholder={tx('concurrency.groupPlaceholder')}
                    disabled={isExternalJob}
                  />
                </div>

                <div className="form-group jf-span">
                  <label>
                    <InfoTip text={tx('rateUses.hint')} />{tx('rateUses.title')}
                  </label>
                  <RateLimitUses
                    value={formData.rateLimits}
                    onChange={uses => setFormData(prev => ({ ...prev, rateLimits: uses }))}
                    disabled={isExternalJob}
                  />
                </div>

                <div className="form-group">
                  <label htmlFor="priority">{t('fields.priority')}</label>
                  <Select
                    id="priority"
                    name="priority"
                    value={formData.priority}
                    onChange={handleChange}
                    disabled={isExternalJob}
                  >
                    {[0, 1, 2, 3, 4, 5, 6, 7, 8, 9].map(p => (
                      <option key={p} value={p}>
                        {p === 0 ? t('form.priorityLowest', { value: p }) : p === 9 ? t('form.priorityHighest', { value: p }) : p}
                      </option>
                    ))}
                  </Select>
                  <small>{t('form.hints.priority')}</small>
                </div>

                {scheduleType === 'cron' && (
                  <div className="form-group">
                    <label htmlFor="missedRunPolicy">{t('fields.missedRuns')}</label>
                    <Select
                      id="missedRunPolicy"
                      name="missedRunPolicy"
                      value={formData.missedRunPolicy}
                      onChange={handleChange}
                      disabled={isExternalJob}
                    >
                      {MISSED_RUN_POLICIES.map(p => (
                        <option key={p.value} value={p.value}>{p.label}</option>
                      ))}
                    </Select>
                    <small>{MISSED_RUN_POLICIES.find(p => p.value === parseInt(formData.missedRunPolicy))?.description} {t('form.hints.missedRuns')}</small>
                  </div>
                )}

                {scheduleType === 'cron' && parseInt(formData.missedRunPolicy) === 2 && (
                  <div className="form-group">
                    <label htmlFor="maxCatchUpRuns">{t('form.fields.maxCatchUp')}</label>
                    <input
                      type="number"
                      id="maxCatchUpRuns"
                      name="maxCatchUpRuns"
                      value={formData.maxCatchUpRuns}
                      onChange={handleChange}
                      min="1"
                      max="100"
                      disabled={isExternalJob}
                    />
                    <small>{t('form.hints.maxCatchUp')}</small>
                  </div>
                )}

                <div className="form-group jf-span">
                  <span className="jf-label">{t('fields.exclusionCalendars')}</span>
                  {calendars.length === 0 ? (
                    <small>
                      <Trans t={t} i18nKey="form.noCalendars" components={{ navlink: <Link to="/calendars" /> }} />
                    </small>
                  ) : (
                    <div className="jf-calendars">
                      {calendars.map(calendar => (
                        <label
                          key={calendar.id}
                          className={`jf-calendar ${formData.exclusionCalendarIds.includes(calendar.id) ? 'is-on' : ''}`}
                          title={calendar.description || ''}
                        >
                          <input
                            type="checkbox"
                            checked={formData.exclusionCalendarIds.includes(calendar.id)}
                            onChange={() => toggleCalendar(calendar.id)}
                            disabled={isExternalJob}
                          />
                          <span>{calendar.name}</span>
                        </label>
                      ))}
                    </div>
                  )}
                  <small>{t('form.hints.calendars')}</small>
                </div>
              </div>
            </div>
          </section>

          {/* Auto-Disable */}
          <section className={`jf-card jf-sec ${isExternalJob ? 'is-locked' : ''}`} id="jf-autoDisable" data-section="autoDisable">
            <div className="jf-card-h">
              <h3><Icon name="power_off" size={18} />{t('autoDisable.sectionTitle')}</h3>
              {statuses.autoDisable === 'error' && <span className="jf-badge is-bad">{t('jobForm2:status.error')}</span>}
              {isExternalJob && <span className="jf-lock">{t('form.notForExternal')}</span>}
            </div>
            <div className="jf-card-b">
              <div className="jf-grid jf-g3">
                <div className="form-group">
                  <div className="jf-switch-row">
                    <div>
                      <span className="jf-label">{t('form.fields.enableAutoDisable')}</span>
                      <small>{t('form.hints.autoDisable')}</small>
                    </div>
                    <div className="jf-switch-wrap">
                      <input
                        type="checkbox"
                        name="enabled"
                        checked={formData.autoDisableSettings.enabled}
                        onChange={handleAutoDisableChange}
                        id="autoDisableEnabled"
                        className="jf-switch-input"
                        disabled={isExternalJob}
                      />
                      <label htmlFor="autoDisableEnabled" className={`jf-switch ${isExternalJob ? 'is-disabled' : ''}`}>
                        <span className="jf-switch-slider"></span>
                      </label>
                      <span className="jf-switch-status">
                        {formData.autoDisableSettings.enabled ? t('common:values.enabled') : t('common:values.disabled')}
                      </span>
                    </div>
                  </div>
                </div>

                {formData.autoDisableSettings.enabled && (
                  <>
                    <div className="form-group">
                      <label htmlFor="threshold">
                        {t('autoDisable.threshold')}
                      </label>
                      <input
                        type="number"
                        id="threshold"
                        name="threshold"
                        value={formData.autoDisableSettings.threshold}
                        onChange={handleAutoDisableChange}
                        min="1"
                        max="100"
                        placeholder={t('form.placeholders.threshold')}
                        disabled={isExternalJob}
                      />
                      <small>{t('form.hints.threshold')}</small>
                    </div>

                    <div className="form-group">
                      <label htmlFor="failureWindowMinutes">
                        {t('form.fields.failureWindow')}
                      </label>
                      <input
                        type="number"
                        id="failureWindowMinutes"
                        name="failureWindowMinutes"
                        value={formData.autoDisableSettings.failureWindowMinutes}
                        onChange={handleAutoDisableChange}
                        min="1"
                        max="10080"
                        placeholder={t('form.placeholders.failureWindow')}
                        disabled={isExternalJob}
                      />
                      <small>{t('form.hints.failureWindow')}</small>
                    </div>
                  </>
                )}
              </div>
            </div>
          </section>

          {/* Sticky save bar */}
          <div className={`jf-save-bar ${error ? 'is-bad' : ''}`}>
            {error ? (
              <>
                <Icon name="error" size={16} />
                <span className="jf-save-msg">{error}</span>
              </>
            ) : invalidSections.length > 0 ? (
              <>
                <span className="jf-dot is-bad" />
                <span className="jf-save-msg">{t('jobForm2:saveBar.invalid', { count: invalidSections.length })}</span>
                <button type="button" className="btn btn-sm btn-secondary" onClick={() => scrollToSection(invalidSections[0].id)}>
                  {t('jobForm2:saveBar.show')}
                </button>
              </>
            ) : !isEditMode && incompleteSections.length > 0 ? (
              <>
                <span className="jf-dot is-warn" />
                <span className="jf-save-msg">{t('jobForm2:saveBar.incomplete', { count: incompleteSections.length })}</span>
                <button type="button" className="btn btn-sm btn-secondary" onClick={() => scrollToSection(incompleteSections[0].id)}>
                  {t('jobForm2:saveBar.show')}
                </button>
              </>
            ) : isDirty ? (
              <>
                <span className="jf-dot is-warn" />
                <span className="jf-save-msg">
                  {changed.length > 0
                    ? t('jobForm2:saveBar.unsaved', { count: changed.length, fields: formatList(changed) })
                    : t('form.unsaved')}
                </span>
              </>
            ) : (
              <>
                <span className="jf-dot is-good" />
                <span className="jf-save-msg">{isEditMode ? t('jobForm2:saveBar.noChanges') : t('jobForm2:saveBar.ready')}</span>
              </>
            )}
            <div className="jf-save-actions">
              <button type="button" onClick={handleCancel} className="btn btn-secondary">
                {t('common:actions.cancel')}
              </button>
              <button type="submit" disabled={loading} className="btn btn-primary" data-tour="jobs.save">
                {saveLabel}
              </button>
            </div>
          </div>
        </form>

        {/* Live summary, tips and tools */}
        <aside className="jf-aside">
          <JobFormSummary
            formData={formData}
            scheduleType={scheduleType}
            selectedWorker={selectedWorker}
            calendars={calendars}
            executeAtIso={executeAtIso}
          />

          <div className="jf-card jf-tips">
            <div className="jf-card-h"><h3><Icon name="lightbulb" size={16} />{t('tips.title')}</h3></div>
            <div className="jf-card-b">
              <p><Trans t={t} i18nKey="tips.executionTimeout" components={{ b: <strong /> }} /></p>
              <p><Trans t={t} i18nKey="tips.zombieTimeout" components={{ b: <strong /> }} /></p>
              <p><strong>{t('tips.concurrentPolicies')}</strong></p>
              <ul>
                <li><Trans t={t} i18nKey="tips.skip" components={{ b: <strong /> }} /></li>
                <li><Trans t={t} i18nKey="tips.queue" components={{ b: <strong /> }} /></li>
              </ul>
              <p><Trans t={t} i18nKey="tips.autoDisable" components={{ b: <strong /> }} /></p>
              <p><Trans t={t} i18nKey="tips.tags" components={{ b: <strong /> }} /></p>
            </div>
          </div>

          {/* JSON String Converter Card */}
          <JsonStringConverter />
        </aside>
      </div>
    </div>
  )
}

export default JobForm
