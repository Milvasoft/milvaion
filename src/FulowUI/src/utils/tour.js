import api from '../services/api'
import { currentLanguage, t } from '../i18n'
import { getApiErrorMessage } from './errorUtils'

/*
 * The guided tour: Klavoz (https://github.com/Milvasoft/klavoz) reads the screen, points at the next control and waits.
 * Fulow's API writes the steps with the project's own AI connection (/aiassistant/tour), in Klavoz's protocol.
 *
 * What the code of a page does for it: data-tour names on controls, the app's map in klavoz.map.json, and the two
 * functions below. `npm run klavoz:check` compares the map with the names.
 */

/** What still stops saving, by the page that says so. Kept here, because the tour is loaded with the first one started. */
const requirements = new Map()
let klavoz = null
let language = null

const answer = (body, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

/** Klavoz's calls through Fulow's API client, which adds the token, the project and the language and refreshes the session. */
export const tourFetch = async (url, init = {}) => {
  const path = String(url).replace(/^.*\/v1\/tour\//, '/aiassistant/tour/')

  try {
    const response = await api.post(path, JSON.parse(init.body), { signal: init.signal })
    return answer(response.data)
  } catch (err) {
    if (init.signal?.aborted) throw err
    return answer({ error: getApiErrorMessage(err) }, 400)
  }
}

async function load() {
  const current = currentLanguage()
  if (klavoz && language === current) return klavoz

  const { createKlavoz } = await import('klavoz')
  klavoz?.destroy()
  language = current
  klavoz = createKlavoz({
    server: '/klavoz',
    fetch: tourFetch,
    // The "i" before a field only explains it.
    ignore: '.info-tip',
    labels: {
      tourTitle: t('assistant:tour.title'),
      step: t('assistant:tour.step', { number: '{n}' }),
      reading: t('assistant:tour.reading'),
      thinking: t('assistant:tour.thinking'),
      next: t('assistant:tour.next'),
      skip: t('assistant:tour.skip'),
      retry: t('assistant:tour.retry'),
      finish: t('assistant:tour.finish'),
      close: t('assistant:tour.close'),
      timeout: t('assistant:tour.timeout'),
      error: t('shared:errors.unexpected'),
    },
    theme: {
      accent: 'var(--accent-color)',
      onAccent: 'var(--accent-contrast)',
      background: 'var(--bg-secondary)',
      text: 'var(--text-primary)',
      muted: 'var(--text-secondary)',
      border: 'var(--border-color)',
      font: 'inherit',
      // Above the app's dialogs (10000) and its open lists and pickers (10200): a step can point inside any of them.
      zIndex: 10300,
    },
  })
  requirements.forEach((list, key) => klavoz.setRequirements(key, list))

  return klavoz
}

/** Starts a tour towards what the user wants to do, written by the chosen AI connection. */
export async function startTour(goal, connectionId) {
  const tours = await load()
  await tours.startTour({ goal, model: connectionId })
}

/** Ends the tour, if one is on. */
export const stopTour = () => klavoz?.stopTour()

/** What a page says still stops saving, from its own check. An empty list clears it; clear it when the page goes away. */
export function setTourRequirements(key, list) {
  if (list?.length) requirements.set(key, list)
  else requirements.delete(key)

  klavoz?.setRequirements(key, list ?? [])
}

/**
 * Tells a running tour what just succeeded, such as "workflow saved". In English, after the API said yes. The tour goes on
 * when the user asked for more than that.
 */
export const reportToTour = (fact) => klavoz?.report(fact)
