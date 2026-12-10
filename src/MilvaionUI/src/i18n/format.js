import cronstrue from 'cronstrue'
import 'cronstrue/locales/tr'
import 'cronstrue/locales/ja'
import 'cronstrue/locales/zh_CN'
import 'cronstrue/locales/fr'
import { currentLanguage, intlLocale } from './index'
import { languageInfo } from './languages'

/*
 * Locale-aware formatting in the language the user chose, not the browser's. Use these instead of
 * value.toLocaleString() / new Date().toLocaleString(), which follow the operating system.
 */

/** 1234.5 -> "1,234.5" (en) / "1.234,5" (tr). Null or undefined -> fallback. */
export function formatNumber(value, options, fallback = '—') {
  if (value === null || value === undefined || value === '' || Number.isNaN(Number(value))) return fallback

  return new Intl.NumberFormat(intlLocale(), options).format(Number(value))
}

/** 0.257 -> "25.7%" / "%25,7". */
export function formatPercent(ratio, maximumFractionDigits = 1, fallback = '—') {
  return formatNumber(ratio, { style: 'percent', maximumFractionDigits }, fallback)
}

const toDate = (value) => {
  if (value === null || value === undefined || value === '') return null
  const date = value instanceof Date ? value : new Date(value)
  return Number.isNaN(date.getTime()) ? null : date
}

/** Date and time, e.g. "Dec 3, 2026, 2:05 PM" / "3 Ara 2026 14:05" / "2026/12/03 14:05". */
export function formatDateTimeIntl(value, options = { dateStyle: 'medium', timeStyle: 'short' }, fallback = '—') {
  const date = toDate(value)
  return date ? new Intl.DateTimeFormat(intlLocale(), options).format(date) : fallback
}

/** Date only. */
export const formatDateIntl = (value, fallback = '—') => formatDateTimeIntl(value, { dateStyle: 'medium' }, fallback)

/** Time only. */
export const formatTimeIntl = (value, fallback = '—') => formatDateTimeIntl(value, { timeStyle: 'medium' }, fallback)

/** "3 minutes ago" / "3 dakika önce" / "3 分前" from a date. */
export function formatRelativeIntl(value, now = new Date(), fallback = '—') {
  const date = toDate(value)
  if (!date) return fallback

  const seconds = Math.round((date.getTime() - now.getTime()) / 1000)
  const abs = Math.abs(seconds)
  const rtf = new Intl.RelativeTimeFormat(intlLocale(), { numeric: 'auto' })

  if (abs < 60) return rtf.format(seconds, 'second')
  if (abs < 3600) return rtf.format(Math.round(seconds / 60), 'minute')
  if (abs < 86400) return rtf.format(Math.round(seconds / 3600), 'hour')
  if (abs < 86400 * 30) return rtf.format(Math.round(seconds / 86400), 'day')
  if (abs < 86400 * 365) return rtf.format(Math.round(seconds / (86400 * 30)), 'month')
  return rtf.format(Math.round(seconds / (86400 * 365)), 'year')
}

/** "a, b and c" / "a, b ve c" / "a、b、c". */
export function formatList(items, type = 'conjunction') {
  return new Intl.ListFormat(intlLocale(), { style: 'long', type }).format(items.map(String))
}

/**
 * A cron expression in words, in the chosen language. Throws like cronstrue.toString on an invalid
 * expression; pass { throwExceptionOnParseError: false } to get the error text instead.
 */
export function describeCron(expression, options = {}) {
  return cronstrue.toString(expression, {
    use24HourTimeFormat: currentLanguage() !== 'en',
    ...options,
    locale: languageInfo(currentLanguage()).cron,
  })
}
