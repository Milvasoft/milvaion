import { useState } from 'react'
import PropTypes from 'prop-types'
import projectService from '../../services/projectService'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { ProjectBadge } from '../../components/ProjectSwitcher'
import { FormError, FormModal } from './projectUi'
import { PROJECT_COLORS, SLUG_PATTERN, messageOf, slugFromName } from './projectFormat'

/** Creating a project, or changing the name, description and color of one. */
function ProjectFormModal({ project, onClose, onSaved }) {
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
    if (!form.name.trim()) return setError('Name is required.')
    if (isNew && (!SLUG_PATTERN.test(form.slug) || form.slug.includes('--'))) return setError('The slug must be 2 to 40 lowercase letters, digits and dashes, and start and end with a letter or digit.')

    setSaving(true)
    setError('')

    try {
      const body = { name: form.name.trim(), description: form.description.trim() || null, color: form.color }
      const response = isNew ? await projectService.create({ ...body, slug: form.slug }) : await projectService.update({ ...body, id: project.id })

      if (response?.isSuccess === false) {
        setError(messageOf(response))
        return
      }

      await onSaved(isNew)
    } catch (err) {
      setError(getApiErrorMessage(err, 'Failed to save the project'))
    } finally {
      setSaving(false)
    }
  }

  return (
    <FormModal
      title={isNew ? 'New project' : `Edit ${project.name}`}
      onClose={onClose}
      footer={(
        <>
          <button className="btn-cancel" onClick={onClose}>Cancel</button>
          <button className="btn-submit" onClick={submit} disabled={saving}>{saving ? 'Saving…' : isNew ? 'Create project' : 'Save'}</button>
        </>
      )}
    >
      <FormError message={error} />

      <div className="form-group">
        <label htmlFor="projectName">Name *</label>
        <input id="projectName" className="form-input" value={form.name} onChange={(e) => setName(e.target.value)} placeholder="e.g. Retail" autoFocus maxLength={100} />
      </div>

      <div className="form-group">
        <label htmlFor="projectSlug">Slug {isNew && '*'}</label>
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
        <span className="field-hint">
          {isNew
            ? <>Clients name the project with it, in the <code>X-Milvaion-Project</code> header. It cannot change later.</>
            : 'The slug never changes: clients and keys refer to it.'}
        </span>
      </div>

      <div className="form-group">
        <label htmlFor="projectDescription">Description</label>
        <input id="projectDescription" className="form-input" value={form.description} onChange={(e) => setForm(prev => ({ ...prev, description: e.target.value }))} placeholder="Who works here, and on what" maxLength={500} />
      </div>

      <div className="form-group">
        <span className="form-label">Color</span>
        <div className="projects-colors" role="radiogroup" aria-label="Color">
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
            <span>{form.name || 'Project'}</span>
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
