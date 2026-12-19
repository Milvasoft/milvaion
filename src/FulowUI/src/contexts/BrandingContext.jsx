import { createContext, useContext, useEffect, useState, useCallback } from 'react'
import { useTranslation } from 'react-i18next'
import settingsService from '../services/settingsService'
import useDataChanged from '../hooks/useDataChanged'

/**
 * App-wide branding (title, subtitle) sourced from the public settings endpoint.
 *
 * Kept deliberately small: the logo and favicon are static files and are not managed here -
 * only the runtime-configurable text. Everything falls back to the shipped defaults, so the UI
 * renders correctly before the fetch resolves or if the request fails.
 */

// A subtitle left empty in the settings shows the shipped one, in the language of the panel.
const DEFAULTS = {
  title: 'Fulow',
  subtitle: null,
}

const BrandingContext = createContext({ title: DEFAULTS.title, subtitle: '', refresh: () => {} })

export function BrandingProvider({ children }) {
  const { t } = useTranslation('shared')
  const [branding, setBranding] = useState(DEFAULTS)

  const refresh = useCallback(async () => {
    try {
      const data = await settingsService.getPublicSettings()
      setBranding({
        title: data?.title || DEFAULTS.title,
        subtitle: data?.subtitle || DEFAULTS.subtitle,
      })
    } catch {
      // Keep the defaults; branding is non-critical and must never block the app.
    }
  }, [])

  useDataChanged(() => refresh())

  useEffect(() => {
    refresh()
  }, [refresh])

  // Reflect the title in the browser tab.
  useEffect(() => {
    if (branding.title) document.title = branding.title
  }, [branding.title])

  return (
    <BrandingContext.Provider value={{ ...branding, subtitle: branding.subtitle || t('branding.defaultSubtitle'), refresh }}>
      {children}
    </BrandingContext.Provider>
  )
}

export function useBranding() {
  return useContext(BrandingContext)
}
