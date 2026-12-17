/* Colours and recharts styling shared by the report pages (see ReportKit.jsx for the components). */

export const TONE_COLOR = {
  good: 'var(--success-color)',
  bad: 'var(--error-color)',
  warn: 'var(--warning-color)',
  run: 'var(--info-color, #3b82f6)',
  accent: 'var(--accent-color)',
  idle: 'var(--text-muted)',
}

/** Recharts props shared by every chart, so axes, grid and tooltip look alike in both themes. */
export const CHART = {
  margin: { top: 12, right: 16, left: 4, bottom: 4 },
  grid: { strokeDasharray: '3 3', stroke: 'var(--border-color)', vertical: false },
  axis: { stroke: 'var(--text-muted)', tick: { fontSize: 11, fill: 'var(--text-secondary)' }, tickLine: false, axisLine: { stroke: 'var(--border-color)' } },
  tooltip: {
    contentStyle: {
      background: 'var(--surface-2, var(--surface-1))',
      border: '1px solid var(--border-color)',
      borderRadius: 10,
      fontSize: 12,
      boxShadow: '0 8px 24px rgba(0,0,0,.25)',
    },
    labelStyle: { color: 'var(--text-secondary)', marginBottom: 4 },
    itemStyle: { color: 'var(--text-primary)' },
    cursor: { fill: 'rgba(var(--overlay-rgb), .04)' },
  },
  legend: { wrapperStyle: { fontSize: 12, paddingTop: 8 }, iconType: 'circle', iconSize: 8 },
}

/** A palette for series that are not tied to a state (one colour per job, worker...). */
export const SERIES_COLORS = ['#6BA3BE', '#a78bfa', '#34d399', '#f59e0b', '#f472b6', '#60a5fa', '#f87171', '#2dd4bf', '#c084fc', '#facc15']

/** The tone of a success rate (higher is better). */
export const successTone = (rate) => (rate >= 95 ? 'good' : rate >= 80 ? 'warn' : 'bad')
