import ReactDOM from 'react-dom/client'
// Before the app: its listener has to come before the router's.
import './utils/popStateGuard'
import App from './App.jsx'
import { initI18n } from './i18n'
import './index.css'
import './styles/page.css'
import './styles/detail.css'
import './styles/controls.css'
import './styles/table.css'
import './styles/motion.css'
import './styles/drawer.css'
import { registerSW } from 'virtual:pwa-register'

// A service worker is origin-scoped, so a PWA left registered on localhost:3000 keeps serving its cached
// shell to whatever app later runs on that same port - a blank page until a hard refresh (Ctrl+F5) bypasses
// it. We don't want PWA caching during local development at all, so on localhost we unregister any existing
// worker and drop its caches, and only register the service worker on real hosts.
const isLocalhost = ['localhost', '127.0.0.1', '[::1]'].includes(location.hostname)

if (isLocalhost) {
  if ('serviceWorker' in navigator)
    navigator.serviceWorker.getRegistrations().then(regs => regs.forEach(r => r.unregister())).catch(() => {})

  if (typeof caches !== 'undefined')
    caches.keys().then(keys => keys.forEach(k => caches.delete(k))).catch(() => {})
} else {
  // Earlier releases cached authenticated API responses here. Nothing writes to it any more; drop what is left.
  if (typeof caches !== 'undefined')
    caches.delete('api-cache').catch(() => {})

  const updateSW = registerSW({
    onNeedRefresh() {
      console.log('🔄 New content available, please refresh.')
      setTimeout(() => {
        updateSW(true)
      }, 5000)
    },
    onOfflineReady() {
      console.log('✅ App ready to work offline')
    },
    onRegistered(registration) {
      console.log('✅ Service Worker registered')

      // A dashboard tab stays open for days and never navigates (client-side routing), so the browser's own
      // update check rarely runs and a new release kept being served from the old precache. Check every five
      // minutes and whenever the tab comes back into view; autoUpdate then activates the new worker and reloads.
      const checkForUpdate = () => registration?.update().catch(() => {})

      setInterval(checkForUpdate, 5 * 60 * 1000)

      document.addEventListener('visibilitychange', () => {
        if (document.visibilityState === 'visible') checkForUpdate()
      })
    },
    onRegisterError(error) {
      console.error('❌ Service Worker registration failed:', error)
    }
  })
}

window.addEventListener('unhandledrejection', (event) => {
  const errorMessage = event.reason?.message || event.reason?.toString() || ''

  const isExtensionError = 
    errorMessage.includes('message channel closed') ||
    errorMessage.includes('Extension context invalidated') ||
    errorMessage.includes('extensions::') ||
    errorMessage.includes('chrome-extension://') ||
    event.reason?.stack?.includes('extensions/')

  if (isExtensionError) {
    console.warn('⚠️ Browser extension error suppressed (safe to ignore)')
    event.preventDefault()
    return
  }

  console.error('Unhandled promise rejection:', event.reason)
})

// Translations first: the first paint is already in the user's language.
initI18n().finally(() => {
  ReactDOM.createRoot(document.getElementById('root')).render(
    <App />
  )
})
