import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { useLocation } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import Icon from '../Icon'
import assistantService from '../../services/assistantService'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { readScreen, TOUR_START_EVENT, WORKFLOW_SAVED_EVENT } from '../../utils/tourScreen'
import './TourHost.css'

const MODE_KEY = 'fulow.tour.mode'
const STEP_TIMEOUT = 90_000
const SETTLE = 600
const MAX_STEPS = 25
const BUBBLE_WIDTH = 320

const newId = () => (crypto.randomUUID ? crypto.randomUUID() : `${Date.now()}-${Math.random()}`)

/**
 * The guided tour: started from the assistant with a goal, it asks the server for one step at a time from the screen as it
 * is now, points at that step's element and waits for the user to do it (a click, typing, a new page). Any other move
 * makes it read the screen again, so the tour follows the user instead of a script. It only shows; it never clicks.
 */
function TourHost() {
  const { t } = useTranslation('assistant')
  const location = useLocation()
  const [tour, setTour] = useState(null)
  const [step, setStep] = useState(null)
  const [status, setStatus] = useState('idle') // idle, loading, step, done, timeout, error
  const [error, setError] = useState('')
  const [rect, setRect] = useState(null)
  const [mode, setMode] = useState(() => { try { return localStorage.getItem(MODE_KEY) || 'tagged' } catch { return 'tagged' } })
  const tourRef = useRef(null)
  const elRef = useRef(null)
  const modeRef = useRef(mode)
  const bubbleRef = useRef(null)
  const pendingRef = useRef(false)

  useEffect(() => { modeRef.current = mode; try { localStorage.setItem(MODE_KEY, mode) } catch { /* private mode */ } }, [mode])

  const finish = useCallback((outcome) => {
    const current = tourRef.current
    if (!current) return
    assistantService.tourFinish({ tourId: current.id, mode: current.mode, outcome, goalReached: current.goalReached, steps: current.steps.length }).catch(() => {})
    tourRef.current = null
    elRef.current = null
    setTour(null)
    setStep(null)
    setRect(null)
    setStatus('idle')
  }, [])

  // Asks for the next step; outcome says what the user did with the one shown.
  const next = useCallback(async (outcome) => {
    const current = tourRef.current
    if (!current || pendingRef.current) return
    pendingRef.current = true

    if (outcome && current.last) current.steps.push({ target: current.last.label, text: current.last.text, outcome })
    current.last = null
    elRef.current = null
    setRect(null)
    setStatus('loading')
    setError('')

    if (current.steps.length >= MAX_STEPS) {
      pendingRef.current = false
      finish('limit')
      return
    }

    await new Promise(resolve => setTimeout(resolve, outcome ? SETTLE : 0))
    if (tourRef.current !== current) { pendingRef.current = false; return }

    current.mode = modeRef.current
    const screen = readScreen(current.mode)

    try {
      const response = await assistantService.tourNext({
        connectionId: current.connectionId,
        tourId: current.id,
        goal: current.goal,
        mode: current.mode,
        route: screen.route,
        title: screen.title,
        state: screen.state + (current.goalReached ? '; the workflow was saved' : ''),
        elements: screen.elements,
        unmet: screen.unmet,
        steps: current.steps,
        screenMs: screen.ms
      })
      if (tourRef.current !== current) return

      const data = response.data
      const el = data.target ? screen.map.get(data.target) : null
      const label = data.target ? screen.elements.find(e => e.id === data.target)?.label : null

      current.metrics.push({ screenMs: screen.ms, modelMs: data.modelMs, inputTokens: data.inputTokens, outputTokens: data.outputTokens, cost: data.cost, elements: screen.elements.length })
      current.last = { label, text: data.text }
      elRef.current = el
      setStep({ ...data, number: current.steps.length + 1, screenMs: screen.ms, elements: screen.elements.length })
      setStatus(data.done ? 'done' : 'step')

      if (el) el.scrollIntoView({ block: 'nearest', inline: 'nearest' })
    } catch (err) {
      if (tourRef.current !== current) return
      setError(getApiErrorMessage(err))
      setStatus('error')
    } finally {
      pendingRef.current = false
    }
  }, [finish])

  // Started by the assistant's Show me button.
  useEffect(() => {
    const start = (event) => {
      const { goal, connectionId } = event.detail || {}
      if (!goal || !connectionId) return
      if (tourRef.current) finish('restarted')
      const created = { id: newId(), goal, connectionId, mode: modeRef.current, steps: [], metrics: [], last: null, goalReached: false, startedAt: Date.now() }
      tourRef.current = created
      setTour(created)
      next(null)
    }
    window.addEventListener(TOUR_START_EVENT, start)
    return () => window.removeEventListener(TOUR_START_EVENT, start)
  }, [finish, next])

  // The target action of the workflow tour.
  useEffect(() => {
    const saved = () => { if (tourRef.current) tourRef.current.goalReached = true }
    window.addEventListener(WORKFLOW_SAVED_EVENT, saved)
    return () => window.removeEventListener(WORKFLOW_SAVED_EVENT, saved)
  }, [])

  // Waits for the user to do the step, or for anything else they do.
  useEffect(() => {
    if (status !== 'step' || !step) return
    const el = elRef.current
    let typing = null

    const onClick = (event) => {
      if (bubbleRef.current?.contains(event.target)) return
      if (event.target.closest?.('.as-dock-host')) return
      const hit = el && (el === event.target || el.contains(event.target))
      if (step.waitFor === 'input' && hit) return
      next(hit ? 'done' : 'offtrack')
    }
    const onInput = (event) => {
      if (!el || !(el === event.target || el.contains(event.target))) return
      clearTimeout(typing)
      typing = setTimeout(() => next('done'), 1500)
    }

    document.addEventListener('click', onClick, true)
    document.addEventListener('input', onInput, true)
    const timer = setTimeout(() => setStatus('timeout'), STEP_TIMEOUT)

    return () => {
      document.removeEventListener('click', onClick, true)
      document.removeEventListener('input', onInput, true)
      clearTimeout(timer)
      clearTimeout(typing)
    }
  }, [status, step, next])

  // A new page: the step that expected it is done; any other step is read again from the new screen.
  const lastPath = useRef(location.pathname)
  useEffect(() => {
    if (lastPath.current === location.pathname) return
    lastPath.current = location.pathname
    if (status === 'step' && step) next(step.waitFor === 'route' || step.waitFor === 'click' ? 'done' : 'offtrack')
  }, [location.pathname, status, step, next])

  // Follows the element as the page moves; a step whose element is gone reads the screen again.
  useLayoutEffect(() => {
    if (status !== 'step') return
    let frame
    const follow = () => {
      const el = elRef.current
      if (el) {
        if (!el.isConnected) { next('offtrack'); return }
        const r = el.getBoundingClientRect()
        setRect(prev => (prev && prev.top === r.top && prev.left === r.left && prev.width === r.width && prev.height === r.height) ? prev : { top: r.top, left: r.left, width: r.width, height: r.height })
      }
      frame = requestAnimationFrame(follow)
    }
    follow()
    return () => cancelAnimationFrame(frame)
  }, [status, step, next])

  useEffect(() => {
    if (!tour) return
    const onKey = (event) => { if (event.key === 'Escape') finish('closed') }
    document.addEventListener('keydown', onKey)
    return () => document.removeEventListener('keydown', onKey)
  }, [tour, finish])

  if (!tour) return null

  const pad = 6
  const bubbleStyle = (() => {
    const height = bubbleRef.current?.offsetHeight || 160
    if (!rect) return { left: Math.max(16, window.innerWidth / 2 - BUBBLE_WIDTH / 2), top: Math.max(16, window.innerHeight / 2 - height / 2) }
    const roomRight = window.innerWidth - (rect.left + rect.width)
    const roomBelow = window.innerHeight - (rect.top + rect.height)
    let left; let top
    // Below or above the target first, so the bubble never sits on a toolbar beside it; beside it only for a tall,
    // narrow target such as a sidebar link that has no room above or below.
    // A sidebar link: beside it, so the links under it stay in view.
    if (rect.left + rect.width < 320 && roomRight > BUBBLE_WIDTH + 24) { left = rect.left + rect.width + 16; top = rect.top - 8 }
    else if (roomBelow > height + 24) { left = rect.left + rect.width / 2 - BUBBLE_WIDTH / 2; top = rect.top + rect.height + 14 }
    else if (rect.top > height + 24) { left = rect.left + rect.width / 2 - BUBBLE_WIDTH / 2; top = rect.top - height - 14 }
    else if (roomRight > BUBBLE_WIDTH + 24) { left = rect.left + rect.width + 16; top = rect.top }
    else { left = rect.left - BUBBLE_WIDTH - 16; top = rect.top }
    return { left: Math.min(Math.max(16, left), window.innerWidth - BUBBLE_WIDTH - 16), top: Math.min(Math.max(16, top), window.innerHeight - height - 16) }
  })()

  const metrics = step && `${step.screenMs} + ${step.modelMs} ms · ${(step.inputTokens ?? 0) + (step.outputTokens ?? 0)} tok${step.cost != null ? ` · $${Number(step.cost).toFixed(4)}` : ''} · ${step.elements} el.`

  return createPortal(
    <div className="tour-root" aria-live="polite">
      {rect && status === 'step' && (
        <div className="tour-spot" style={{ top: rect.top - pad, left: rect.left - pad, width: rect.width + pad * 2, height: rect.height + pad * 2 }} />
      )}
      <div ref={bubbleRef} className="tour-bubble" role="dialog" aria-label={t('tour.title')} style={{ ...bubbleStyle, width: BUBBLE_WIDTH }}>
        <header className="tour-head">
          <Icon name="tour" size={16} />
          <span className="tour-title">{status === 'loading' ? t('tour.reading') : t('tour.step', { number: step?.number ?? 1 })}</span>
          <button type="button" className="tour-icon" onClick={() => finish('closed')} title={t('tour.close')} aria-label={t('tour.close')}><Icon name="close" size={16} /></button>
        </header>

        {status === 'loading' && <p className="tour-text tour-muted"><Icon name="progress_activity" size={16} className="mv-spin" /> {t('tour.thinking')}</p>}
        {(status === 'step' || status === 'done') && <p className="tour-text">{step?.text}</p>}
        {status === 'timeout' && <p className="tour-text">{t('tour.timeout')}</p>}
        {status === 'error' && <p className="tour-text tour-error" role="alert">{error}</p>}

        <footer className="tour-foot">
          <select className="tour-mode" value={mode} onChange={(e) => setMode(e.target.value)} title={t('tour.modeHint')} aria-label={t('tour.mode')}>
            <option value="tagged">{t('tour.tagged')}</option>
            <option value="untagged">{t('tour.untagged')}</option>
          </select>
          <span className="tour-spacer" />
          {status === 'step' && (
            step?.waitFor === 'none'
              ? <button type="button" className="tour-btn tour-btn--primary" onClick={() => next('done')}>{t('tour.next')}</button>
              : <button type="button" className="tour-btn" onClick={() => next('skipped')}>{t('tour.skip')}</button>
          )}
          {(status === 'timeout' || status === 'error') && <button type="button" className="tour-btn tour-btn--primary" onClick={() => next(status === 'timeout' ? 'timeout' : null)}>{t('tour.retry')}</button>}
          {status === 'done' && <button type="button" className="tour-btn tour-btn--primary" onClick={() => finish('done')}>{t('tour.finish')}</button>}
        </footer>
        {metrics && status !== 'loading' && <p className="tour-metrics" title={step?.model}>{metrics}</p>}
      </div>
    </div>,
    document.body
  )
}

export default TourHost
