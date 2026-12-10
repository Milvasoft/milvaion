import { createContext, useContext, useState, useEffect, useCallback } from 'react'
import PropTypes from 'prop-types'
import usePreference from '../hooks/usePreference'

const ThemeContext = createContext()

export const THEMES = {
  LIGHT: 'light',
  DARK: 'dark',
}

/** What the user chose: a fixed theme, or whatever the operating system uses. */
export const THEME_PREFERENCES = {
  LIGHT: 'light',
  DARK: 'dark',
  SYSTEM: 'system',
}

/** The device's last theme: used before sign-in and until the user's own preference is known. */
const STORAGE_KEY = 'milvaion-theme'
/** The key of the theme in the user's preferences (services/preferenceStore). */
const PREFERENCE_KEY = 'theme'
const LIGHT_QUERY = '(prefers-color-scheme: light)'

function systemTheme() {
  return window.matchMedia && window.matchMedia(LIGHT_QUERY).matches ? THEMES.LIGHT : THEMES.DARK
}

const isPreference = (value) => Object.values(THEME_PREFERENCES).includes(value)

function readDevicePreference() {
  try {
    const saved = localStorage.getItem(STORAGE_KEY)
    return isPreference(saved) ? saved : THEME_PREFERENCES.SYSTEM
  } catch {
    return THEME_PREFERENCES.SYSTEM
  }
}

export function ThemeProvider({ children }) {
  // The signed-in user's choice is kept in their preferences, so it follows them to other browsers. Before
  // sign-in, or for a user who never chose, the device's last choice applies; nothing at all means "system".
  const [stored, setStored] = usePreference(PREFERENCE_KEY, undefined)
  const [device, setDevice] = useState(readDevicePreference)
  const preference = isPreference(stored) ? stored : device
  const [osTheme, setOsTheme] = useState(systemTheme)

  const setPreferenceState = useCallback((next) => {
    setDevice(next)
    // "system" is the default, so it is not stored.
    setStored(next === THEME_PREFERENCES.SYSTEM ? null : next)
  }, [setStored])

  const theme = preference === THEME_PREFERENCES.SYSTEM ? osTheme : preference

  useEffect(() => {
    document.documentElement.setAttribute('data-theme', theme)
  }, [theme])

  useEffect(() => {
    try {
      localStorage.setItem(STORAGE_KEY, preference)
    } catch {
      // Storage off: the theme still applies for this page.
    }
  }, [preference])

  // Follow the operating system live; only visible while the preference is "system".
  useEffect(() => {
    if (!window.matchMedia) return undefined
    const mediaQuery = window.matchMedia(LIGHT_QUERY)
    const handleChange = (e) => setOsTheme(e.matches ? THEMES.LIGHT : THEMES.DARK)
    mediaQuery.addEventListener('change', handleChange)
    return () => mediaQuery.removeEventListener('change', handleChange)
  }, [])

  /**
   * Applies a change of the resolved theme with a circular reveal from the clicked control, using the View
   * Transitions API. Falls back to an instant change on unsupported browsers, reduced motion or without an event.
   */
  const withReveal = useCallback((apply, event) => {
    const isViewTransitionSupported = 'startViewTransition' in document
    const prefersReducedMotion = window.matchMedia?.('(prefers-reduced-motion: reduce)').matches

    if (!isViewTransitionSupported || prefersReducedMotion || !event?.currentTarget) {
      apply()
      return
    }

    const rect = event.currentTarget.getBoundingClientRect()
    const x = rect.left + rect.width / 2
    const y = rect.top + rect.height / 2
    const maxRadius = Math.hypot(
      Math.max(x, window.innerWidth - x),
      Math.max(y, window.innerHeight - y)
    )

    document.documentElement.style.setProperty('--theme-toggle-x', `${x}px`)
    document.documentElement.style.setProperty('--theme-toggle-y', `${y}px`)
    document.documentElement.style.setProperty('--theme-toggle-r', `${maxRadius}px`)

    document.startViewTransition(apply)
  }, [])

  /** Sets the preference (light, dark or system). Animates only when the visible theme changes. */
  const setPreference = useCallback((next, event = null) => {
    if (!isPreference(next)) return
    const nextTheme = next === THEME_PREFERENCES.SYSTEM ? systemTheme() : next
    if (nextTheme === theme) {
      setPreferenceState(next)
      return
    }
    withReveal(() => setPreferenceState(next), event)
  }, [theme, withReveal, setPreferenceState])

  /** Kept for callers that set a theme directly; same as choosing that preference. */
  const setTheme = useCallback((next) => setPreference(next), [setPreference])

  /**
   * The sidebar button: switches to the opposite of what is on screen and makes it an explicit choice.
   *
   * @param {MouseEvent|null} event - Click event from toggle button (optional)
   */
  const toggleTheme = useCallback((event = null) => {
    setPreference(theme === THEMES.DARK ? THEMES.LIGHT : THEMES.DARK, event)
  }, [theme, setPreference])

  const value = {
    theme,
    preference,
    setPreference,
    setTheme,
    toggleTheme,
    isDark: theme === THEMES.DARK,
    isLight: theme === THEMES.LIGHT,
  }

  return (
    <ThemeContext.Provider value={value}>
      {children}
    </ThemeContext.Provider>
  )
}

ThemeProvider.propTypes = {
  children: PropTypes.node.isRequired
}

export function useTheme() {
  const context = useContext(ThemeContext)
  if (context === undefined) {
    throw new Error('useTheme must be used within a ThemeProvider')
  }
  return context
}

export default ThemeContext
