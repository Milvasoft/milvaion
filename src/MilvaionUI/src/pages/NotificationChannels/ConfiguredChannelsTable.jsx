import { useTranslation, Trans } from 'react-i18next'
import { Link } from 'react-router-dom'
import { configuredTypeLabel, visibleAlerts } from './configuredChannels'
import './ConfiguredChannelsTable.css'

/**
 * The channels of the configuration file, read-only: no edit, delete or test, only what they are set to and which alert
 * rules use them.
 */
function ConfiguredChannelsTable({ rows }) {
  const { t } = useTranslation(['notifications', 'settings'])

  if (rows.length === 0) return null

  const alertName = (name) => t(`settings:alertTypes.${name}`, { defaultValue: name })

  const rules = (row) => {
    if (row.alwaysOn) return <span className="mv-table-muted" title={t('configured.alwaysOnHint')}>{t('configured.alwaysOn')}</span>

    if (row.unused) {
      return (
        <Link to="/settings/alert-rules" className="ds-badge ds-badge-warning" title={t('configured.unusedHint')}>
          {t('configured.unused')}
        </Link>
      )
    }

    if (row.usedBy.length === 0) return <span className="mv-table-muted">-</span>

    const { shown, hidden } = visibleAlerts(row.usedBy)

    return (
      <span className="configured-channel-rules" title={row.usedBy.map(alertName).join(', ')}>
        {shown.map(alertName).join(', ')}
        {hidden > 0 && <span className="mv-table-muted"> {t('configured.moreAlerts', { count: hidden })}</span>}
      </span>
    )
  }

  return (
    <section className="configured-channels" aria-labelledby="configured-channels-title">
      <div className="configured-channels-head">
        <h3 id="configured-channels-title">{t('configured.title')}</h3>
        <p>
          <Trans t={t} i18nKey="configured.description" components={{ code: <code /> }} />
        </p>
      </div>

      <div className="mv-table-card">
        <div className="mv-table-scroll">
          <table className="mv-table">
            <thead>
              <tr>
                <th>{t('columns.channel')}</th>
                <th>{t('common:fields.type')}</th>
                <th>{t('common:fields.status')}</th>
                <th>{t('configured.columns.target')}</th>
                <th>{t('configured.columns.rules')}</th>
              </tr>
            </thead>
            <tbody>
              {rows.map(row => (
                <tr key={row.name} className="mv-table-row" data-channel={row.name}>
                  <td>
                    <span className="mv-table-primary">{row.name}</span>
                    <span className="ds-badge ds-badge-info configured-channel-badge" title={t('configured.badgeHint', { name: row.name })}>
                      {t('configured.badge')}
                    </span>
                  </td>
                  <td>{configuredTypeLabel(row.name, t)}</td>
                  <td>
                    <div className="provider-badges">
                      <span className={`ds-badge ${row.enabled ? 'ds-badge-success' : 'ds-badge-neutral'}`}>
                        {row.enabled ? t('common:values.enabled') : t('common:values.disabled')}
                      </span>
                      {row.sendOnlyInProduction && (
                        <span
                          className={`ds-badge ${row.idleHere ? 'ds-badge-warning' : 'ds-badge-info'}`}
                          title={row.idleHere ? t('configured.idleHere') : t('configured.productionOnlyHint')}
                        >
                          {t('configured.productionOnly')}
                        </span>
                      )}
                    </div>
                  </td>
                  <td>{row.alwaysOn ? t('configured.types.dashboard') : (row.defaultTarget || <span className="mv-table-muted">-</span>)}</td>
                  <td>{rules(row)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </div>
    </section>
  )
}

export default ConfiguredChannelsTable
