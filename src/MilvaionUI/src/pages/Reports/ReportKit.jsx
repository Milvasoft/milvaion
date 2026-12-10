import Icon from '../../components/Icon'

/*
 * Small building blocks of the report pages, so every report reads the same way:
 *
 *   <ReportKpis items={[{ label, value, tone, icon, sub, onClick, active }]} />   a row of figure tiles
 *   <ReportPanel icon title meta actions>...</ReportPanel>                          a card around a chart or table
 *   <Meter value={72} tone="good" />                                               a thin bar for a percentage
 *
 * Chart styling and colours live in reportTheme.js.
 */

/** A row of figure tiles. A tile with onClick is a filter: `active` marks the chosen one. */
export function ReportKpis({ items }) {
  return (
    <div className="rp-kpis">
      {items.filter(Boolean).map((item, i) => {
        const Tag = item.onClick ? 'button' : 'div'

        return (
          <Tag
            key={item.key ?? item.label ?? i}
            type={item.onClick ? 'button' : undefined}
            className={'rp-kpi' + (item.tone ? ` is-${item.tone}` : '') + (item.onClick ? ' is-click' : '') + (item.active ? ' is-active' : '')}
            onClick={item.onClick}
            aria-pressed={item.onClick ? !!item.active : undefined}
            title={item.title}
          >
            <span className="rp-kpi-label">
              {item.icon && <Icon name={item.icon} size={14} />}
              {item.label}
            </span>
            <span className="rp-kpi-value">{item.value}</span>
            {item.sub && <span className="rp-kpi-sub">{item.sub}</span>}
          </Tag>
        )
      })}
    </div>
  )
}

/** A card with a title row, for a chart, a table or a grid. */
export function ReportPanel({ icon, title, meta, actions, flush = false, className = '', children }) {
  return (
    <section className={'rp-panel ' + className}>
      {(title || actions) && (
        <header className="rp-panel-h">
          <h3>
            {icon && <Icon name={icon} size={16} />}
            <span>{title}</span>
            {meta != null && <span className="rp-panel-meta">{meta}</span>}
          </h3>
          {actions && <div className="rp-panel-actions">{actions}</div>}
        </header>
      )}
      <div className={'rp-panel-b' + (flush ? ' is-flush' : '')}>{children}</div>
    </section>
  )
}

/** A thin horizontal bar for a value between 0 and 100. */
export function Meter({ value, tone = 'accent', title }) {
  const width = Math.max(0, Math.min(100, Number(value) || 0))

  return (
    <span className={`rp-meter is-${tone}`} title={title}>
      <span style={{ width: `${width}%` }} />
    </span>
  )
}
