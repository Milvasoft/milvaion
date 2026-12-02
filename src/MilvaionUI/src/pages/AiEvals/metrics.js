// Values of AiEvalMetricType on the API.
export const JUDGE = 4

export const METRICS = [
  { value: 0, label: 'Contains', valueLabel: 'Text (empty: the expected text of the case)' },
  { value: 1, label: 'Regular expression', valueLabel: 'Pattern *' },
  { value: 2, label: 'Length', valueLabel: '' },
  { value: 3, label: 'JSON schema', valueLabel: 'Schema *' },
  { value: JUDGE, label: 'Judge', valueLabel: 'Criteria *' }
]
