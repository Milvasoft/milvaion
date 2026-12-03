import moment from 'moment'
import { t } from '../i18n'
import { formatNumber, formatRelativeIntl } from '../i18n/format'
import { intlLocale } from '../i18n'

/*
 * Moment parses and does arithmetic; text is formatted with Intl in the chosen language. Moment's own locales
 * are not used: under Vite a locale file can register on a different moment instance than this one.
 * The localized moment tokens callers pass map to Intl styles.
 */
const LOCALIZED_FORMATS = {
  L: { dateStyle: 'short' },
  l: { dateStyle: 'short' },
  LL: { dateStyle: 'long' },
  ll: { dateStyle: 'medium' },
  LLL: { dateStyle: 'long', timeStyle: 'short' },
  lll: { dateStyle: 'medium', timeStyle: 'short' },
  LLLL: { dateStyle: 'full', timeStyle: 'short' },
  llll: { dateStyle: 'medium', timeStyle: 'short' },
  LT: { timeStyle: 'short' },
  LTS: { timeStyle: 'medium' },
  'LL LTS': { dateStyle: 'long', timeStyle: 'medium' },
}

/**
 * Format date from API (ISO 8601) to human readable format
 * @param {string|Date} date - Date string or Date object
 * @param {string} format - Moment.js format string (default: 'LLL')
 * @returns {string} Formatted date string
 */
export const formatDate = (date, format = 'LLL') => {
  if (!date) return '-'

  const momentDate = moment(date)

  if (!momentDate.isValid()) {
    console.warn('Invalid date:', date)
    return '-'
  }

  const intl = LOCALIZED_FORMATS[format]

  return intl ? new Intl.DateTimeFormat(intlLocale(), intl).format(momentDate.toDate()) : momentDate.format(format)
}

/**
 * Format date to relative time (e.g., "2 hours ago")
 * @param {string|Date} date - Date string or Date object
 * @returns {string} Relative time string
 */
export const formatRelativeTime = (date) => {
  if (!date) return '-'

  const momentDate = moment(date)

  if (!momentDate.isValid()) {
    console.warn('Invalid date:', date)
    return '-'
  }

  return formatRelativeIntl(momentDate.toDate())
}

/**
 * Calculate duration between two dates
 * @param {string|Date} startDate - Start date
 * @param {string|Date} endDate - End date (optional, defaults to now)
 * @returns {string} Duration string (e.g., "2h 30m 15s")
 */
export const formatDuration = (startDate, endDate = null) => {
  if (!startDate) return '-'

  const start = moment(startDate)
  const end = endDate ? moment(endDate) : moment()

  if (!start.isValid()) {
    console.warn('Invalid start date:', startDate)
    return '-'
  }

  if (endDate && !end.isValid()) {
    console.warn('Invalid end date:', endDate)
    return '-'
  }

  const duration = moment.duration(end.diff(start))

  const days = Math.floor(duration.asDays())
  const hours = duration.hours()
  const minutes = duration.minutes()
  const seconds = duration.seconds()
  const milliseconds = duration.milliseconds()

  const parts = []
  if (days > 0) parts.push(t('common:time.units.d', { count: days }))
  if (hours > 0) parts.push(t('common:time.units.h', { count: hours }))
  if (minutes > 0) parts.push(t('common:time.units.m', { count: minutes }))
  if (seconds > 0) parts.push(t('common:time.units.s', { count: seconds }))

  // Show milliseconds if total duration is less than 1 second
  if (parts.length === 0) {
    parts.push(t('common:time.units.ms', { count: milliseconds }))
  }

  return parts.join(' ')
}

/**
 * Format a span of milliseconds as a short duration.
 *
 * Deliberately shorter than `formatDuration`: in a table column the value has to be read
 * at a glance and compared with the rows around it, so it stops at two units and drops to
 * one decimal for sub-minute runs rather than listing every part.
 *
 * @param {number} ms
 * @returns {string|null} Null when there is nothing sensible to show.
 */
export const formatDurationMs = (ms) => {
  if (ms === null || ms === undefined || Number.isNaN(ms)) return null

  if (ms < 1000) return t('common:time.units.ms', { count: Math.max(0, Math.round(ms)) })
  if (ms < 60000) return t('common:time.units.sDecimal', { value: formatNumber(ms / 1000, { minimumFractionDigits: 1, maximumFractionDigits: 1 }) })

  const minutes = Math.floor(ms / 60000)
  const seconds = Math.round((ms % 60000) / 1000)

  if (minutes < 60) return `${t('common:time.units.m', { count: minutes })} ${t('common:time.units.s', { count: seconds })}`

  return `${t('common:time.units.h', { count: Math.floor(minutes / 60) })} ${t('common:time.units.m', { count: minutes % 60 })}`
}

/**
 * Format date to short format (e.g., "Dec 20, 2025")
 * @param {string|Date} date - Date string or Date object
 * @returns {string} Short date string
 */
export const formatDateShort = (date) => {
  return formatDate(date, 'll')
}

/**
 * Format date to time only (e.g., "5:58 PM")
 * @param {string|Date} date - Date string or Date object
 * @returns {string} Time string
 */
export const formatTime = (date) => {
  return formatDate(date, 'LT')
}

/**
 * Format date to date and time (e.g., "Dec 20, 2025 5:58 PM")
 * @param {string|Date} date - Date string or Date object
 * @returns {string} Date and time string
 */
export const formatDateTime = (date) => {
  return formatDate(date, 'lll')
}

/**
 * Check if date is valid and not DateTime.MinValue (0001-01-01)
 * @param {string|Date} date - Date string or Date object
 * @returns {boolean} True if date is valid and not MinValue
 */
export const isValidDate = (date) => {
  if (!date) return false

  const momentDate = moment(date)

  if (!momentDate.isValid()) return false

  // Check for DateTime.MinValue (year 1) or very old dates
  if (momentDate.year() < 1900) return false

  return true
}

/**
 * Format time since date with MinValue check (e.g., "2h ago", "Never")
 * Uses UTC comparison to avoid timezone issues with backend timestamps
 * @param {string|Date} date - Date string or Date object (expected in UTC/ISO 8601)
 * @returns {string} Time ago string or "Never"
 */
export const formatTimeSince = (date) => {
  if (!isValidDate(date)) return t('common:time.noHeartbeat')

  const momentDate = moment.utc(date)
  const seconds = moment.utc().diff(momentDate, 'seconds')

  if (seconds <= 2) return t('common:time.justNow')
  if (seconds < 60) return t('common:time.secondsAgo', { count: seconds })
  if (seconds < 3600) return t('common:time.minutesAgo', { count: Math.floor(seconds / 60) })
  if (seconds < 86400) return t('common:time.hoursAgo', { count: Math.floor(seconds / 3600) })
  return t('common:time.daysAgo', { count: Math.floor(seconds / 86400) })
}

/**
 * Parses an instant returned by the API. The API stores UTC; a value without "Z" or an offset is still UTC,
 * so it must not be read as local time (which is what `new Date("2026-12-01T05:54:00")` would do).
 * @param {string|Date} value
 * @returns {Date|null}
 */
export const parseApiInstant = (value) => {
  if (!value) return null
  if (value instanceof Date) return value

  const text = String(value)
  const date = /[zZ]|[+-]\d\d:?\d\d$/.test(text) ? new Date(text) : new Date(`${text}Z`)

  return Number.isNaN(date.getTime()) ? null : date
}

/**
 * Formats a UTC instant from the API as the "YYYY-MM-DDTHH:mm" wall clock value of the browser's time zone,
 * the format of a datetime picker.
 * @param {string|Date} value
 * @returns {string}
 */
export const toLocalDateTimeInput = (value) => {
  const date = parseApiInstant(value)
  if (!date) return ''

  const pad = (n) => String(n).padStart(2, '0')

  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}T${pad(date.getHours())}:${pad(date.getMinutes())}`
}

/**
 * Converts a "YYYY-MM-DDTHH:mm" wall clock value in the browser's time zone to a UTC ISO string for the API.
 * @param {string} value
 * @returns {string|null}
 */
export const localDateTimeInputToIso = (value) => {
  const m = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})/.exec(value || '')
  if (!m) return null

  return new Date(+m[1], +m[2] - 1, +m[3], +m[4], +m[5], 0, 0).toISOString()
}
