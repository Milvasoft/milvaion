import { t } from '../../i18n'
import { formatNumber, formatDateTimeIntl } from '../../i18n/format'

/*
 * Formatting shared by the report pages, in the language the user chose. Every function reads the
 * language when it is called, never at module load.
 */

/** A number with exactly `digits` fraction digits: 12.5 -> "12.50" / "12,50". */
export const fixed = (value, digits) =>
  formatNumber(value, { minimumFractionDigits: digits, maximumFractionDigits: digits }, '0')

/** A plain number in the user's locale (thousand separators, decimal mark). For chart ticks too. */
export const num = (value) => formatNumber(value, undefined, '0')

/** A value given in percent (12.5 = 12.5%), with exactly `digits` fraction digits. */
export const pct = (value, digits = 1) =>
  formatNumber(Number(value) / 100, { style: 'percent', minimumFractionDigits: digits, maximumFractionDigits: digits }, '—')

/** A value given in percent, with at most `digits` fraction digits. */
export const pctMax = (value, digits = 2) =>
  formatNumber(Number(value) / 100, { style: 'percent', maximumFractionDigits: digits }, '—')

/** Seconds with a unit: "1.5s" / "1,5 sn" / "1.5秒". `digits` fixes the fraction digits when given. */
export const secs = (value, digits) =>
  t('common:time.units.sDecimal', { value: digits === undefined ? num(value) : fixed(value, digits) })

/** The time of a data point on a time axis: day, short month, hour and minute. */
export const chartTime = (timestamp) =>
  formatDateTimeIntl(timestamp, { day: '2-digit', month: 'short', hour: '2-digit', minute: '2-digit' })

/** The report period the API sends (Daily, Weekly, Monthly, Custom), translated; unknown values as they are. */
export const periodLabel = (period) => (period ? t(`reports:period.${period}`, { defaultValue: period }) : '')
