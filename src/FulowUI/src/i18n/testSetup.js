import { changeLanguage, initI18n } from './index'

// Tests read English texts, whatever the language of the machine that runs them.
await initI18n()
await changeLanguage('en', { remember: false })
