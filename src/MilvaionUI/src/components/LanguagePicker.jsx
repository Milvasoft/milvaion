import { useTranslation } from 'react-i18next'
import Icon from './Icon'
import { changeLanguage } from '../i18n'
import { LANGUAGES, languageInfo, markLanguageChosenBeforeSignIn, matchLanguage } from '../i18n/languages'
import accountService from '../services/accountService'
import authService from '../services/authService'
import './LanguagePicker.css'

/**
 * Switches the panel language. Saved in this browser, and in the user's profile when signed in, so the
 * choice follows the user to another browser.
 *
 * variant "select": a compact drop-down (login page). variant "list": one button per language (account menu, profile).
 */
function LanguagePicker({ variant = 'select', onChanged, className = '' }) {
  const { t, i18n } = useTranslation()
  const current = matchLanguage(i18n.language) ?? 'en'

  const choose = async (code) => {
    if (code === current) return

    await changeLanguage(code)

    if (authService.isAuthenticated()) {
      accountService.updateLanguage(languageInfo(code).api).catch(() => {
        // The browser keeps the choice; the profile is updated next time.
      })
    } else {
      // Chosen before signing in: it goes to the profile after sign-in instead of being replaced by the profile's.
      markLanguageChosenBeforeSignIn()
    }

    onChanged?.(code)
  }

  if (variant === 'list') {
    return (
      <div className={`language-picker-list ${className}`} role="group" aria-label={t('language.choose')}>
        {LANGUAGES.map(lang => (
          <button
            key={lang.code}
            type="button"
            lang={lang.code}
            className={`language-picker-option${lang.code === current ? ' is-current' : ''}`}
            aria-pressed={lang.code === current}
            onClick={() => choose(lang.code)}
          >
            <span>{lang.label}</span>
            {lang.code === current && <Icon name="check" size={16} />}
          </button>
        ))}
      </div>
    )
  }

  return (
    <label className={`language-picker-select ${className}`} title={t('language.choose')}>
      <Icon name="translate" size={16} />
      <span className="sr-only">{t('language.label')}</span>
      <select value={current} onChange={e => choose(e.target.value)} aria-label={t('language.choose')}>
        {LANGUAGES.map(lang => (
          <option key={lang.code} value={lang.code} lang={lang.code}>{lang.label}</option>
        ))}
      </select>
    </label>
  )
}

export default LanguagePicker
