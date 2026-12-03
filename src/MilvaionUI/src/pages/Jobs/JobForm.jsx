import { useState, useEffect, useCallback, useRef, useMemo } from 'react'
import { useParams, useNavigate, Link } from 'react-router-dom'
import jobService from '../../services/jobService'
import workerService from '../../services/workerService'
import Icon from '../../components/Icon'
import CronExpressionInput from '../../components/CronExpressionInput'
import JsonStringConverter from '../../components/JsonStringConverter'
import JsonEditor from '../../components/JsonEditor'
import JobDataChoiceFields from '../../components/JobDataChoiceFields'
import TimeZonePicker from '../../components/TimeZonePicker'
import DateTimePicker from '../../components/DateTimePicker'
import { toLocalDateTimeInput, localDateTimeInputToIso } from '../../utils/dateUtils'
import calendarService from '../../services/calendarService'
import { MISSED_RUN_POLICIES } from '../../utils/timeZones'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { getWorkerLanguage } from '../../utils/workerLanguage'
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
    concurrentExecutionPolicy: 0, // 0=Skip, 1=Queue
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

  const loadJob = useCallback(async () => {
    try {
      setLoading(true)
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

  useEffect(() => {
    const initializeForm = async () => {
      await loadWorkers()
      if (isEditMode) {
        await loadJob()
      }
    }
    initializeForm()
  }, [isEditMode, loadWorkers, loadJob])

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

      navigate(isEditMode ? `/jobs/${id}` : '/jobs')
    } catch (err) {
      setError(err.response?.data?.message || t('form.saveFailed'))
      console.error(err)
    } finally {
      setLoading(false)
    }
  }

  const handleCancel = () => {
    if (isDirty && !window.confirm(t('form.leaveConfirm'))) return

    navigate(isEditMode ? `/jobs/${id}` : '/jobs')
  }

  if (loading && isEditMode) {
    return (
      <div className="page job-form-container">
        <div className="page-header">
          <h1><Icon name="edit" size={28} /> {t('form.editTitle')}</h1>
        </div>
        <SkeletonForm fields={7} />
      </div>
    )
  }

  return (
    <div className="page job-form-container">
      <div className="form-header">
        <div className="form-header-left">
          <Link to={isEditMode ? `/jobs/${id}` : '/jobs'} className="back-icon-btn" title={isEditMode ? t('form.backToDetail') : t('detail.back')}>
            <Icon name="arrow_back" size={24} />
          </Link>
          <div className="form-header-content">
            <h1>
              {/*<Icon name={isEditMode ? 'edit' : 'add'} size={28} />*/}
              <span>{isEditMode ? t('form.editTitle') : t('list.create')}</span>

            </h1>
            <p className="form-subtitle">
              {isEditMode
                ? t('form.editSubtitle')
                : t('form.createSubtitle')
              }
            </p>
          </div>
        </div>

        {/* Form Actions - moved to header */}
        <div className="form-actions">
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
            {loading ? (
              <>
                <Icon name="schedule" size={18} />
                {t('common:state.saving')}
              </>
            ) : isEditMode ? (
              <>
                <Icon name="save" size={18} />
                {t('form.update')}
              </>
            ) : (
              <>
                <Icon name="add" size={18} />
                {t('form.createButton')}
              </>
            )}
          </button>
        </div>
      </div>

      {error && <div className="error-message">{error}</div>}

      {/* External Job Warning Banner */}
      {isExternalJob && (
        <div className="external-job-warning">
          <div className="warning-icon">
            <Icon name="cloud_sync" size={24} />
          </div>
          <div className="warning-content">
            <h3>{t('badges.externalJob')}</h3>
            <p>
              {t('form.externalWarning', { id: formData.externalJobInfo?.externalJobId })}
            </p>
          </div>
        </div>
      )}

      <form onSubmit={handleSubmit} className="job-form" id="job-form">
        {/* Main Form Section */}
        <div className="main-form-section">
          {/* Basic Information Card */}
          <div className="form-card">
            <div className="form-section">
              <h3 className="form-section-title"><Icon name="badge" size={18} />{t('form.sections.basic')}</h3>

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

              <div className="form-group">
                <label htmlFor="tags">{t('common:fields.tags')}</label>
                <div className="tags-input-container">

                  <div className="tag-input-wrapper">
                    <input
                      type="text"
                      id="tags"
                      value={tagInput}
                      onChange={(e) => setTagInput(e.target.value)}
                      onKeyDown={handleAddTag}
                      placeholder={t('form.placeholders.tag')}
                    />
                    <button
                      type="button"
                      onClick={handleAddTag}
                      style={{ maxWidth: '100px' }}
                      className="btn btn-sm btn-secondary"
                    >
                      {t('common:actions.add')}
                    </button>
                  </div>
                  <div className="tags-list">
                    {formData.tags.map((tag, index) => (
                      <span key={index} className="tag">
                        {tag}
                        <button
                          type="button"
                          onClick={() => handleRemoveTag(tag)}
                          className="tag-remove"
                          title={t('form.removeTag')}
                        >
                          ×
                        </button>
                      </span>
                    ))}
                  </div>
                </div>
                <small>{t('form.hints.tags')}</small>
              </div>
            </div>
          </div>

          {/* Worker & Job Type Card */}
          <div className={`form-card ${isExternalJob || isEditMode ? 'disabled-section' : ''}`}>
            <div className="form-section">
              <h3 className="form-section-title">
                <Icon name="engineering" size={18} />
                {t('form.sections.worker')}
                {isExternalJob && <span className="external-label">{t('form.managedExternally')}</span>}
                {!isExternalJob && isEditMode && <span className="external-label">{t('form.cannotChange')}</span>}
              </h3>

              <div className="form-row">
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
          </div>

          {/* Schedule Card */}
          <div className={`form-card ${isExternalJob ? 'disabled-section' : ''}`}>
            <div className="form-section">
              <h3 className="form-section-title">
                <Icon name="schedule" size={18} />
                {t('filters.schedule')}
                {isExternalJob && <span className="external-label">{t('form.managedExternally')}</span>}
              </h3>

              <div className="form-group">
                <label>
                  {t('fields.scheduleType')} <span className="required">*</span>
                </label>
                <div className="radio-group">
                  <label className={`radio-option ${isExternalJob ? 'disabled' : ''}`}>
                    <input
                      type="radio"
                      value="cron"
                      checked={scheduleType === 'cron'}
                      onChange={(e) => setScheduleType(e.target.value)}
                      disabled={isExternalJob}
                    />
                    <Icon name="refresh" size={18} />
                    <span>{t('form.recurringCron')}</span>
                  </label>
                  <label className={`radio-option ${isExternalJob ? 'disabled' : ''}`}>
                    <input
                      type="radio"
                      value="once"
                      checked={scheduleType === 'once'}
                      onChange={(e) => setScheduleType(e.target.value)}
                      disabled={isExternalJob}
                    />
                    <Icon name="event" size={18} />
                    <span>{t('filters.oneTime')}</span>
                  </label>
                </div>
              </div>

              {scheduleType === 'cron' ? (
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
              ) : null}

              {scheduleType === 'cron' && (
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
              )}

              {scheduleType === 'cron' ? null : (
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
            </div>
          </div>

          {/* Job Data Card */}
          <div className={`form-card ${isExternalJob ? 'disabled-section' : ''}`}>
            <div className="form-section">
              <h3 className="form-section-title">
                <Icon name="data_object" size={18} />
                {t('form.sections.jobData')}
                {isExternalJob && <span className="external-label">{t('form.managedExternally')}</span>}
              </h3>

              {selectedWorker && formData.selectedJobName && selectedWorker.jobDataDefinitions?.[formData.selectedJobName] && (
                <JobDataChoiceFields
                  schema={selectedWorker.jobDataDefinitions[formData.selectedJobName]}
                  value={formData.jobData}
                  onChange={(jobData) => setFormData(prev => ({ ...prev, jobData }))}
                  disabled={isExternalJob}
                />
              )}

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
              {selectedWorker && formData.selectedJobName && selectedWorker.jobDataDefinitions?.[formData.selectedJobName] && (
                <div className="job-data-schema">
                  <div className="schema-header">
                    <Icon name="info" size={18} />
                    <span><Trans t={t} i18nKey="schema.expectedFor" values={{ name: formData.selectedJobName }} components={{ b: <strong /> }} /></span>
                    <button
                      type="button"
                      className="btn btn-sm btn-secondary"
                      onClick={() => {
                        try {
                          const schema = JSON.parse(selectedWorker.jobDataDefinitions[formData.selectedJobName])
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
                    <SchemaViewer schema={selectedWorker.jobDataDefinitions[formData.selectedJobName]} />
                  </div>
                </div>
              )}
            </div>
          </div>
        </div>

        {/* Sidebar */}
        <div className="form-sidebar">
          {/* Settings Card */}
          <div className="sidebar-card">
            <h4 className="sidebar-card-title">
              {t('form.sections.settings')}
              {isExternalJob && <span className="external-label-small">{t('form.someManagedExternally')}</span>}
            </h4>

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
              </Select>
              <small>{t('form.hints.concurrency')}</small>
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

            <div className="form-group">
              <label>{t('fields.exclusionCalendars')}</label>
              {calendars.length === 0 ? (
                <small>
                  <Trans t={t} i18nKey="form.noCalendars" components={{ navlink: <Link to="/calendars" /> }} />
                </small>
              ) : (
                <div className="calendar-checklist">
                  {calendars.map(calendar => (
                    <label key={calendar.id} className="calendar-check" title={calendar.description || ''}>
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

            <div className="form-group">
              <label className="switch-label">
                <span className="switch-label-text">{t('form.fields.activeStatus')}</span>
                <div className="switch-container">
                  <input
                    type="checkbox"
                    name="isActive"
                    checked={formData.isActive}
                    onChange={handleChange}
                    id="isActive"
                    className="switch-input"
                    disabled={isExternalJob}
                    title={isExternalJob ? t('form.titles.externalActive') : ''}
                  />
                  <label htmlFor="isActive" className={`switch ${isExternalJob ? 'disabled' : ''}`}>
                    <span className="switch-slider"></span>
                  </label>
                  <span className="switch-status">
                    {formData.isActive ? t('common:values.active') : t('common:values.inactive')}
                    {isExternalJob && ` ${t('form.externalSuffix')}`}
                  </span>
                </div>
              </label>
              <small>{t('form.hints.active')}</small>
            </div>
          </div>

          {/* Auto-Disable Settings Card */}
          <div className={`sidebar-card ${isExternalJob ? 'disabled-card' : ''}`}>
            <h4 className="sidebar-card-title">
              <Icon name="power_off" size={18} />
              {t('autoDisable.sectionTitle')}
              {isExternalJob && <span className="external-label-small">{t('form.notForExternal')}</span>}
            </h4>

            <div className="form-group">
              <label className="switch-label">
                <span className="switch-label-text">{t('form.fields.enableAutoDisable')}</span>
                <div className="switch-container">
                  <input
                    type="checkbox"
                    name="enabled"
                    checked={formData.autoDisableSettings.enabled}
                    onChange={handleAutoDisableChange}
                    id="autoDisableEnabled"
                    className="switch-input"
                    disabled={isExternalJob}
                  />
                  <label htmlFor="autoDisableEnabled" className={`switch ${isExternalJob ? 'disabled' : ''}`}>
                    <span className="switch-slider"></span>
                  </label>
                  <span className="switch-status">
                    {formData.autoDisableSettings.enabled ? t('common:values.enabled') : t('common:values.disabled')}
                  </span>
                </div>
              </label>
              <small>{t('form.hints.autoDisable')}</small>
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

          {/* Help Card */}
          <div className="sidebar-card">
            <h4 className="sidebar-card-title">{t('tips.title')}</h4>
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

          {/* JSON String Converter Card */}
          <JsonStringConverter />
        </div>

        {/* Form Actions - moved to header */}
      </form>
    </div>
  )
}

export default JobForm
