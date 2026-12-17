import { useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'

/**
 * The job form's section navigator: one entry per section with its number, whether its
 * required fields are filled, and whether it holds a value that cannot be saved.
 */
export default function JobFormNav({ sections, activeId, onSelect }) {
  const { t } = useTranslation('jobForm2')

  return (
    <nav className="jf-steps" aria-label={t('nav.label')}>
      {sections.map((section, index) => {
        const status = section.status || 'optional'

        return (
          <button
            key={section.id}
            type="button"
            className={`jf-step is-${status}${activeId === section.id ? ' is-on' : ''}`}
            onClick={() => onSelect(section.id)}
            aria-current={activeId === section.id ? 'step' : undefined}
            title={t(`status.${status}`)}
          >
            <span className="jf-step-n" aria-hidden="true">
              {status === 'done' ? <Icon name="check" size={12} /> : status === 'error' ? '!' : index + 1}
            </span>
            <span className="jf-step-l">{section.label}</span>
            <span className="jf-sr">{t(`status.${status}`)}</span>
          </button>
        )
      })}
    </nav>
  )
}
