import { useEffect, useMemo, useRef, useState } from 'react'
import { Link } from 'react-router-dom'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from './Icon'
import { useProjects } from '../contexts/ProjectContext'
import { shouldShowSwitcher } from '../services/projectState'
import { userCan } from '../utils/permissions'
import './ProjectSwitcher.css'

/** The first letter of a project, on its color. */
export function ProjectBadge({ project, size = 'md' }) {
  const letter = (project?.name || project?.slug || '?').trim().charAt(0).toUpperCase()

  return (
    <span className={`project-badge project-badge--${size}`} style={project?.color ? { '--project-color': project.color } : undefined} aria-hidden="true">
      {letter}
    </span>
  )
}

ProjectBadge.propTypes = {
  project: PropTypes.object,
  size: PropTypes.oneOf(['sm', 'md']),
}

/**
 * The current project at the top of the sidebar, with a list to switch to another. Shown only
 * while projects are on and the user can work in more than one.
 */
function ProjectSwitcher({ collapsed }) {
  const { t } = useTranslation('components')
  const projects = useProjects()
  const [open, setOpen] = useState(false)
  const [search, setSearch] = useState('')
  const rootRef = useRef(null)

  useEffect(() => {
    if (!open) return undefined

    const close = (e) => {
      if (e.type === 'keydown' ? e.key === 'Escape' : !rootRef.current?.contains(e.target)) setOpen(false)
    }

    document.addEventListener('mousedown', close)
    document.addEventListener('keydown', close)

    return () => {
      document.removeEventListener('mousedown', close)
      document.removeEventListener('keydown', close)
    }
  }, [open])

  const visible = useMemo(() => {
    const term = search.trim().toLowerCase()

    return projects.projects.filter(p => !term || p.name.toLowerCase().includes(term) || p.slug.includes(term))
  }, [projects.projects, search])

  if (!shouldShowSwitcher(projects)) return null

  const current = projects.current
  const canManage = userCan('ProjectManagement.List') || userCan('ProjectMemberManagement.List')

  const choose = (slug) => {
    setOpen(false)
    setSearch('')
    projects.switchTo(slug)
  }

  return (
    <div className={`project-switcher${collapsed ? ' is-collapsed' : ''}`} ref={rootRef}>
      <button
        type="button"
        className="project-switcher-trigger"
        onClick={() => setOpen(o => !o)}
        aria-haspopup="listbox"
        aria-expanded={open}
        title={t('projectSwitcher.title', { name: current?.name ?? '' })}
      >
        <ProjectBadge project={current} />
        {!collapsed && (
          <>
            <span className="project-switcher-text">
              <span className="project-switcher-label">{t('projectSwitcher.label')}</span>
              <span className="project-switcher-name">{current?.name}</span>
            </span>
            {current?.isArchived && <span className="project-switcher-archived">{t('projectSwitcher.archived')}</span>}
            <Icon name="unfold_more" size={18} />
          </>
        )}
      </button>

      {open && (
        <div className="project-switcher-menu" role="listbox" aria-label={t('projectSwitcher.projects')}>
          {projects.projects.length > 6 && (
            <div className="project-switcher-search">
              <Icon name="search" size={16} />
              <input autoFocus type="text" value={search} onChange={(e) => setSearch(e.target.value)} placeholder={t('projectSwitcher.find')} aria-label={t('projectSwitcher.find')} />
            </div>
          )}

          <ul>
            {visible.map(project => (
              <li key={project.slug}>
                <button
                  type="button"
                  role="option"
                  aria-selected={project.slug === current?.slug}
                  className={`project-switcher-option${project.slug === current?.slug ? ' is-current' : ''}`}
                  onClick={() => choose(project.slug)}
                >
                  <ProjectBadge project={project} size="sm" />
                  <span className="project-switcher-option-text">
                    <span>{project.name}</span>
                    <span className="project-switcher-option-meta">
                      {project.slug}{project.role ? ` · ${project.role}` : ''}{project.isArchived ? ` · ${t('projectSwitcher.archivedMeta')}` : ''}
                    </span>
                  </span>
                  {project.slug === current?.slug && <Icon name="check" size={16} />}
                </button>
              </li>
            ))}
            {visible.length === 0 && <li className="project-switcher-empty">{t('projectSwitcher.noMatch')}</li>}
          </ul>

          {canManage && (
            <Link to="/settings/projects" className="project-switcher-manage" onClick={() => setOpen(false)}>
              <Icon name="settings" size={16} />
              <span>{t('projectSwitcher.manage')}</span>
            </Link>
          )}
        </div>
      )}
    </div>
  )
}

ProjectSwitcher.propTypes = {
  collapsed: PropTypes.bool,
}

export default ProjectSwitcher
