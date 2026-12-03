import { t } from '../../i18n'

// Values of AiEvalMetricType on the API.
export const JUDGE = 4

// The labels are getters, so that they are read in the language chosen when they are shown.
const metric = (value, labelKey, valueLabel) => ({
  value,
  get label() { return t(`ai:metrics.${labelKey}`) },
  get valueLabel() { return valueLabel() }
})

export const METRICS = [
  metric(0, 'contains', () => t('ai:metrics.containsValue')),
  metric(1, 'regex', () => `${t('ai:metrics.pattern')} *`),
  metric(2, 'length', () => ''),
  metric(3, 'jsonSchema', () => `${t('ai:metrics.schema')} *`),
  metric(JUDGE, 'judge', () => `${t('ai:metrics.criteria')} *`)
]
