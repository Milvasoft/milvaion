/*
 * The languages the panel speaks. `code` is the i18next language and the folder under ./locales,
 * `api` the culture sent to the API in Accept-Language (one of the API's supported cultures),
 * `intl` the BCP 47 tag used for dates and numbers, `cron` the cronstrue locale name.
 *
 * Plain module without imports, so it can be read by tests and by code that runs before i18next starts.
 */
export const LANGUAGES = [
  { code: 'en', api: 'en-US', intl: 'en-US', cron: 'en', label: 'English' },
  { code: 'tr', api: 'tr-TR', intl: 'tr-TR', cron: 'tr', label: 'Türkçe' },
  { code: 'ja', api: 'ja-JP', intl: 'ja-JP', cron: 'ja', label: '日本語' },
  { code: 'zh-CN', api: 'zh-CN', intl: 'zh-CN', cron: 'zh_CN', label: '简体中文' },
  { code: 'fr', api: 'fr-FR', intl: 'fr-FR', cron: 'fr', label: 'Français' },
]

export const DEFAULT_LANGUAGE = 'en'

export const LANGUAGE_STORAGE_KEY = 'milvaion-language'

/** The language entry for a code, or the default one. */
export const languageInfo = (code) => LANGUAGES.find(l => l.code === code) ?? LANGUAGES[0]

/**
 * Maps a BCP 47 tag ("tr", "tr-TR", "ja-JP", "zh-Hans-CN", "en-GB", "ja-JP" from the API) to a supported
 * language code, or null when the panel does not speak it. Every Chinese tag maps to Simplified Chinese:
 * it is the only Chinese the panel has, and closer for a Traditional reader than English.
 */
export function matchLanguage(tag) {
  if (!tag || typeof tag !== 'string') return null

  const lower = tag.trim().toLowerCase().replace('_', '-')
  const exact = LANGUAGES.find(l => l.code.toLowerCase() === lower || l.api.toLowerCase() === lower)
  if (exact) return exact.code

  const primary = lower.split('-')[0]
  if (primary === 'zh') return 'zh-CN'

  return LANGUAGES.find(l => l.code.split('-')[0] === primary)?.code ?? null
}

/** The language saved by the user in this browser, if any. */
export function storedLanguage() {
  try {
    return matchLanguage(localStorage.getItem(LANGUAGE_STORAGE_KEY))
  } catch {
    return null
  }
}

export function storeLanguage(code) {
  try {
    localStorage.setItem(LANGUAGE_STORAGE_KEY, code)
  } catch {
    // Storage may be blocked; the choice then lasts for this page only.
  }
}

const CHOSEN_BEFORE_SIGN_IN_KEY = 'milvaion-language-chosen-before-sign-in'

/** Remembers that the language was picked on the login page, so sign-in saves it rather than loading the profile's. */
export function markLanguageChosenBeforeSignIn() {
  try {
    sessionStorage.setItem(CHOSEN_BEFORE_SIGN_IN_KEY, '1')
  } catch {
    // Without storage the profile's language applies after sign-in.
  }
}

/** True once if the language was picked on the login page; clears the mark. */
export function takeLanguageChosenBeforeSignIn() {
  try {
    const chosen = sessionStorage.getItem(CHOSEN_BEFORE_SIGN_IN_KEY) === '1'
    sessionStorage.removeItem(CHOSEN_BEFORE_SIGN_IN_KEY)
    return chosen
  } catch {
    return false
  }
}

/** The saved choice, else the first browser language the panel speaks, else English. */
export function detectLanguage(navigatorLanguages = typeof navigator === 'undefined' ? [] : (navigator.languages ?? [navigator.language])) {
  const stored = storedLanguage()
  if (stored) return stored

  for (const tag of navigatorLanguages ?? []) {
    const match = matchLanguage(tag)
    if (match) return match
  }

  return DEFAULT_LANGUAGE
}
