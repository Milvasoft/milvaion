import { useTranslation } from 'react-i18next'
import { describeCron } from '../i18n/format'

export default function CronDisplay({ expression, showTooltip = true }) {
  const { t } = useTranslation('components')

  if (!expression) return <span className="cron-none">{t('cron.oneTime')}</span>

  try {
    const readable = describeCron(expression)
    
    if (showTooltip) {
      return (
        <div className="cron-display-wrapper">
          <span className="cron-readable">{readable}</span>
          <span className="cron-expression" title={expression}>
            ({expression})
          </span>
        </div>
      )
    }
    
    return <span className="cron-readable">{readable}</span>
  } catch (error) {
    return (
      <span className="cron-error" title={t('cron.invalidTitle', { expression })}>
        {t('cron.invalid')}
      </span>
    )
  }
}
