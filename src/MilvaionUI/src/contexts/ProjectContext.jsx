import { createContext, useCallback, useContext, useEffect, useState } from 'react'
import { useLocation, useNavigate } from 'react-router-dom'
import projectService from '../services/projectService'
import signalRService from '../services/signalRService'
import { applyMyProjects, getProjectState, landingPathAfterSwitch, selectProject, subscribeProjects } from '../services/projectState'

const ProjectContext = createContext({ ...getProjectState(), switchTo: () => {}, reload: async () => {} })

/**
 * Loads the projects of the signed-in user and keeps the current one. The pages below render
 * once it is known, so their first requests already go to the right project.
 */
export function ProjectProvider({ children }) {
  const [state, setState] = useState(getProjectState())
  const [ready, setReady] = useState(getProjectState().loaded)
  const navigate = useNavigate()
  const location = useLocation()

  useEffect(() => subscribeProjects(setState), [])

  const reload = useCallback(async () => {
    try {
      const response = await projectService.getMine()
      const previous = getProjectState().current?.slug

      applyMyProjects(response?.data ?? response)

      if (previous && previous !== getProjectState().current?.slug) await signalRService.switchProject()
    } catch {
      // Without the list the dashboard works as it did before projects: in the Default project with the token's permissions.
      applyMyProjects({ enabled: false, projects: [] })
    } finally {
      setReady(true)
    }
  }, [])

  useEffect(() => {
    reload()
  }, [reload])

  const switchTo = useCallback(async (slug) => {
    if (slug === getProjectState().current?.slug || !selectProject(slug)) return

    navigate(landingPathAfterSwitch(location.pathname))
    await signalRService.switchProject()
  }, [navigate, location.pathname])

  if (!ready) return null

  return (
    <ProjectContext.Provider value={{ ...state, switchTo, reload }}>
      {children}
    </ProjectContext.Provider>
  )
}

export function useProjects() {
  return useContext(ProjectContext)
}
