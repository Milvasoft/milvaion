import { useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { Link } from 'react-router-dom'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from './Icon'
import { useProjects } from '../contexts/ProjectContext'
import { shouldShowSwitcher } from '../services/projectState'
import { userCan } from '../utils/permissions'
import { COMMANDS, registerCommand } from '../utils/appCommands'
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
const MENU_EXIT_MS = 140

function ProjectSwitcher({ collapsed }) {
  const { t } = useTranslation('components')
  const projects = useProjects()
  const [open, setOpenState] = useState(false)
  const [leaving, setLeaving] = useState(false)
  const [place, setPlace] = useState(null)
  const [search, setSearch] = useState('')
  const rootRef = useRef(null)
  const menuRef = useRef(null)
  const leaveTimer = useRef(null)

  // Closing plays the menu out before it goes.
  const setOpen = (next) => {
    const value = typeof next === 'function' ? next(open) : next

    clearTimeout(leaveTimer.current)
    if (value) {
      setLeaving(false)
      setOpenState(true)
    } else if (open) {
      setLeaving(true)
      leaveTimer.current = setTimeout(() => { setOpenState(false); setLeaving(false) }, MENU_EXIT_MS)
    }
  }

  useEffect(() => () => clearTimeout(leaveTimer.current), [])

  // The menu is drawn on the page itself, under the button: inside the sidebar it would fall behind the content.
  useLayoutEffect(() => {
    if (!open) return undefined

    const measure = () => {
      const rect = rootRef.current?.querySelector('.project-switcher-trigger')?.getBoundingClientRect()
      if (rect) setPlace({ top: rect.bottom + 6, left: rect.left, width: collapsed ? 240 : Math.max(240, rect.width) })
    }

    measure()
    window.addEventListener('resize', measure)
    window.addEventListener('scroll', measure, true)

    return () => {
      window.removeEventListener('resize', measure)
      window.removeEventListener('scroll', measure, true)
    }
  }, [open, collapsed])

  useEffect(() => {
    if (!open) return undefined

    const close = (e) => {
      if (e.type === 'keydown' ? e.key === 'Escape' : !rootRef.current?.contains(e.target) && !menuRef.current?.contains(e.target)) setOpen(false)
    }

    document.addEventListener('mousedown', close)
    document.addEventListener('keydown', close)

    return () => {
      document.removeEventListener('mousedown', close)
      document.removeEventListener('keydown', close)
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps -- setOpen reads the open state it is called with.
  }, [open])

  const visible = useMemo(() => {
    const term = search.trim().toLowerCase()

    return projects.projects.filter(p => !term || p.name.toLowerCase().includes(term) || p.slug.includes(term))
  }, [projects.projects, search])

  // The command palette's "Switch project" opens this list, while there is more than one project.
  const showSwitcher = shouldShowSwitcher(projects)

  useEffect(() => {
    if (!showSwitcher) return undefined

    return registerCommand(COMMANDS.switchProject, () => {
      rootRef.current?.querySelector('.project-switcher-trigger')?.focus()
      clearTimeout(leaveTimer.current)
      setLeaving(false)
      setOpenState(true)
    })
  }, [showSwitcher])

  if (!showSwitcher) return null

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
        data-tour="projects.switch"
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

      {open && place && createPortal(
        <div
          ref={menuRef}
          className={`project-switcher-menu${leaving ? ' is-leaving' : ''}`}
          style={{ top: place.top, left: place.left, width: place.width }}
          role="listbox"
          aria-label={t('projectSwitcher.projects')}
        >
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
                  data-tour="projects.switch-option"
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
            <Link to="/settings/projects" className="project-switcher-manage" data-tour="projects.manage" onClick={() => setOpen(false)}>
              <Icon name="settings" size={16} />
              <span>{t('projectSwitcher.manage')}</span>
            </Link>
          )}
        </div>,
        document.body,
      )}
    </div>
  )
}

ProjectSwitcher.propTypes = {
  collapsed: PropTypes.bool,
}

export default ProjectSwitcher
