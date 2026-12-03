import i18n from 'i18next'
import { initReactI18next } from 'react-i18next'
import moment from 'moment'
import 'moment/locale/tr'
import 'moment/locale/ja'
import 'moment/locale/zh-cn'
import { DEFAULT_LANGUAGE, LANGUAGES, detectLanguage, languageInfo, matchLanguage, storeLanguage } from './languages'

/*
 * Translations live in ./locales/<language>/<namespace>.json, one namespace per area of the panel
 * (common, layout, jobs, workflows ...). English is the source and is bundled; the other languages
 * are fetched when they are chosen, so a user pays only for the language they read.
 */
const english = import.meta.glob('./locales/en/*.json', { eager: true, import: 'default' })
const others = import.meta.glob(['./locales/*/*.json', '!./locales/en/*.json'], { import: 'default' })

const namespaceOf = (path) => path.split('/').pop().replace(/\.json$/, '')
const languageOf = (path) => path.split('/').slice(-2)[0]

const NAMESPACES = Object.keys(english).map(namespaceOf)

const loaded = new Set([DEFAULT_LANGUAGE])

async function loadLanguage(code) {
  if (loaded.has(code)) return

  const files = Object.entries(others).filter(([path]) => languageOf(path) === code)
  const bundles = await Promise.all(files.map(async ([path, load]) => [namespaceOf(path), await load()]))

  for (const [ns, data] of bundles) i18n.addResourceBundle(code, ns, data, true, true)

  loaded.add(code)
}

const listeners = new Set()

/** Called with the new language code after every change. Returns the unsubscribe function. */
export function onLanguageChanged(listener) {
  listeners.add(listener)
  return () => listeners.delete(listener)
}

function applyLanguage(code) {
  const info = languageInfo(code)

  moment.locale(info.moment)

  if (typeof document !== 'undefined') document.documentElement.lang = info.code
}

/** The language in use. */
export const currentLanguage = () => matchLanguage(i18n.language) ?? DEFAULT_LANGUAGE

/** The culture the API is asked to answer in. */
export const apiLanguage = () => languageInfo(currentLanguage()).api

/** The BCP 47 tag for Intl formatters. */
export const intlLocale = () => languageInfo(currentLanguage()).intl

/**
 * Switches the panel to a language and remembers it in this browser.
 * @param {string} code One of the LANGUAGES codes (an API culture such as "tr-TR" is accepted too).
 * @param {{ remember?: boolean }} [options] remember=false applies it without saving (a language read from the profile is saved too).
 */
export async function changeLanguage(code, { remember = true } = {}) {
  const target = matchLanguage(code) ?? DEFAULT_LANGUAGE

  await loadLanguage(target)
  applyLanguage(target)
  await i18n.changeLanguage(target)

  if (remember) storeLanguage(target)

  listeners.forEach(listener => {
    try {
      listener(target)
    } catch (error) {
      console.error('Language change listener failed', error)
    }
  })
}

let initPromise = null

/** Starts i18next with the detected language. The app renders after it resolves. */
export function initI18n() {
  if (initPromise) return initPromise

  const initial = detectLanguage()

  initPromise = i18n
    .use(initReactI18next)
    .init({
      resources: {
        [DEFAULT_LANGUAGE]: Object.fromEntries(Object.entries(english).map(([path, data]) => [namespaceOf(path), data])),
      },
      partialBundledLanguages: true,
      lng: DEFAULT_LANGUAGE,
      fallbackLng: DEFAULT_LANGUAGE,
      supportedLngs: LANGUAGES.map(l => l.code),
      ns: NAMESPACES,
      defaultNS: 'common',
      fallbackNS: 'common',
      interpolation: { escapeValue: false },
      returnNull: false,
      react: { useSuspense: false },
    })
    .then(() => loadLanguage(initial))
    .then(() => {
      applyLanguage(initial)
      return i18n.changeLanguage(initial)
    })
    .catch(error => {
      // A language file that fails to load leaves the panel in English rather than blank.
      console.error('Loading translations failed', error)
      applyLanguage(DEFAULT_LANGUAGE)
    })

  return initPromise
}

/** Shorthand for code outside React components. Keys are "namespace:key". */
export const t = (...args) => i18n.t(...args)

export default i18n
