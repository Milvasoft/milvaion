import { useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation, Trans } from 'react-i18next'
import projectService from '../../services/projectService'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { ProjectBadge } from '../../components/ProjectSwitcher'
import InfoTip from '../../components/InfoTip'
import { FormError, FormModal } from './projectUi'
import { PROJECT_COLORS, SLUG_PATTERN, messageOf, slugFromName } from './projectFormat'

/** Creating a project, or changing the name, description and color of one. */
function ProjectFormModal({ project, onClose, onSaved }) {
  const { t } = useTranslation('projects')
  const isNew = !project
  const [form, setForm] = useState({
    name: project?.name ?? '',
    slug: project?.slug ?? '',
    description: project?.description ?? '',
    color: project?.color ?? PROJECT_COLORS[0],
  })
  const [slugTouched, setSlugTouched] = useState(false)
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState('')

  const setName = (name) => setForm(prev => ({ ...prev, name, slug: isNew && !slugTouched ? slugFromName(name) : prev.slug }))

  const submit = async () => {
    if (!form.name.trim()) return setError(t('form.nameRequired'))
    if (isNew && (!SLUG_PATTERN.test(form.slug) || form.slug.includes('--'))) return setError(t('form.slugInvalid'))

    setSaving(true)
    setError('')

    try {
      const body = { name: form.name.trim(), description: form.description.trim() || null, color: form.color }
      const response = isNew ? await projectService.create({ ...body, slug: form.slug }) : await projectService.update({ ...body, id: project.id })

      if (response?.isSuccess === false) {
        setError(messageOf(response))
        return
      }

      reportToTour('project saved')
      await onSaved(isNew)
    } catch (err) {
      setError(getApiErrorMessage(err, t('errors.save')))
    } finally {
      setSaving(false)
    }
  }

  return (
    <FormModal
      title={isNew ? t('newProject') : t('form.editTitle', { name: project.name })}
      onClose={onClose}
      scope="projects.form"
      footer={(
        <>
          <button className="btn-cancel" onClick={onClose}>{t('common:actions.cancel')}</button>
          <button className="btn-submit" onClick={submit} data-tour="projects.save" disabled={saving}>{saving ? t('common:state.saving') : isNew ? t('form.create') : t('common:actions.save')}</button>
        </>
      )}
    >
      <FormError message={error} />

      <div className="form-group">
        <label htmlFor="projectName">{t('common:fields.name')} *</label>
        <input id="projectName" className="form-input" value={form.name} onChange={(e) => setName(e.target.value)} placeholder={t('form.namePlaceholder')} autoFocus maxLength={100} />
      </div>

      <div className="form-group">
        <label htmlFor="projectSlug">
          <InfoTip
            text={isNew
              ? <Trans t={t} i18nKey="form.slugHintNew" values={{ header: 'X-Fulow-Project' }} components={{ code: <code /> }} />
              : t('form.slugHintEdit')}
          />
          {t('form.slug')} {isNew && '*'}
        </label>
        <input
          id="projectSlug"
          className="form-input"
          value={form.slug}
          onChange={(e) => { setSlugTouched(true); setForm(prev => ({ ...prev, slug: e.target.value.toLowerCase() })) }}
          disabled={!isNew}
          spellCheck={false}
          autoComplete="off"
          maxLength={40}
        />
      </div>

      <div className="form-group">
        <label htmlFor="projectDescription">{t('common:fields.description')}</label>
        <input id="projectDescription" className="form-input" value={form.description} onChange={(e) => setForm(prev => ({ ...prev, description: e.target.value }))} placeholder={t('form.descriptionPlaceholder')} maxLength={500} />
      </div>

      <div className="form-group">
        <span className="form-label">{t('form.color')}</span>
        <div className="projects-colors" role="radiogroup" aria-label={t('form.color')}>
          {PROJECT_COLORS.map(color => (
            <button
              key={color}
              type="button"
              role="radio"
              aria-checked={form.color === color}
              aria-label={color}
              className={`projects-color${form.color === color ? ' is-selected' : ''}`}
              style={{ background: color }}
              onClick={() => setForm(prev => ({ ...prev, color }))}
            />
          ))}
          <span className="projects-color-preview">
            <ProjectBadge project={{ name: form.name || '?', color: form.color }} />
            <span>{form.name || t('form.previewName')}</span>
          </span>
        </div>
      </div>
    </FormModal>
  )
}

ProjectFormModal.propTypes = {
  project: PropTypes.object,
  onClose: PropTypes.func.isRequired,
  onSaved: PropTypes.func.isRequired,
}

export default ProjectFormModal
