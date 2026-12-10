import { Link } from 'react-router-dom'
import Icon from './Icon'
import './DetailHeader.css'

/*
 * The header card of a detail page (job, workflow, run, execution, worker...):
 *
 *   ┌────────────────────────────────────────────────────────────────────────────┐
 *   │ ←  [icon]  Name  (Active) (v3)                       [Edit] [▶ Run] [🗑] [i] │
 *   │            One line that says what it is.                                    │
 *   ├──────────────┬──────────────┬──────────────┬──────────────┬─────────────────┤
 *   │ Worker       │ Job type     │ Schedule     │ Next run     │ Tags            │
 *   │ command-01   │ CommandJob   │ Every hour   │ in 34 min    │ a  b            │
 *   └──────────────┴──────────────┴──────────────┴──────────────┴─────────────────┘
 *
 * The facts strip is optional. `tone` colours the icon tile with the item's state.
 */

/**
 * @param {string} [backTo]       Where the back arrow goes. Omit for no arrow.
 * @param {string} [backLabel]
 * @param {string} icon           Material symbol name for the tile.
 * @param {'good'|'bad'|'warn'|'run'|'idle'|'accent'} [tone]
 * @param {React.ReactNode} title
 * @param {React.ReactNode} [badges]      Rendered after the title, on the same line.
 * @param {React.ReactNode} [description] One or two lines under the title.
 * @param {React.ReactNode} [actions]     Buttons on the right.
 * @param {{ key?: string, icon?: string, label: string, value: React.ReactNode, sub?: React.ReactNode,
 *           title?: string, mono?: boolean, wide?: boolean, wrap?: boolean }[]} [facts]
 * @param {React.ReactNode} [children]    Extra content under the description (inside the top part).
 */
function DetailHeader({ backTo, backLabel, onBack, icon, tone = 'accent', title, badges, description, actions, facts, children }) {
  const visibleFacts = (facts ?? []).filter(Boolean)

  return (
    <header className="dh">
      <div className="dh-top">
        {backTo && (
          <Link to={backTo} className="dh-back" title={backLabel} aria-label={backLabel}>
            <Icon name="arrow_back" size={20} />
          </Link>
        )}
        {!backTo && onBack && (
          <button type="button" className="dh-back" onClick={onBack} title={backLabel} aria-label={backLabel}>
            <Icon name="arrow_back" size={20} />
          </button>
        )}
        <div className={`dh-ico is-${tone}`}><Icon name={icon} size={22} /></div>
        <div className="dh-title">
          <h1>
            <span className="dh-name">{title}</span>
            {badges}
          </h1>
          {description && <div className="dh-desc">{description}</div>}
          {children}
        </div>
        {actions && <div className="dh-actions">{actions}</div>}
      </div>

      {visibleFacts.length > 0 && (
        <dl className="dh-facts">
          {visibleFacts.map((fact, i) => (
            <div key={fact.key ?? fact.label ?? i} className={'dh-fact' + (fact.wide ? ' is-wide' : '')}>
              <dt>{fact.icon && <Icon name={fact.icon} size={14} />}{fact.label}</dt>
              <dd className={(fact.mono ? 'is-mono' : '') + (fact.wrap ? ' is-wrap' : '')} title={fact.title}>
                {fact.value}
                {fact.sub && <span className="dh-sub">{fact.sub}</span>}
              </dd>
            </div>
          ))}
        </dl>
      )}
    </header>
  )
}

/** A small pill next to the title. */
export function DetailBadge({ tone = 'idle', icon, dot = false, title, children }) {
  return (
    <span className={`dh-badge is-${tone}`} title={title}>
      {dot && <span className="dh-dot" />}
      {icon && <Icon name={icon} size={13} />}
      {children}
    </span>
  )
}

export default DetailHeader
