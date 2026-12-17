/** Number and cost formatting shared by the AI usage report and the AI budgets. */
import { t } from '../../i18n'
import { formatNumber as formatLocaleNumber } from '../../i18n/format'

export const formatNumber = (value) => formatLocaleNumber(value ?? 0)

// Unknown is not zero, so it is never shown as a number.
export const formatCost = (cost) => (cost === null || cost === undefined ? t('common:state.unknown') : formatLocaleNumber(cost, { maximumFractionDigits: 6 }))
