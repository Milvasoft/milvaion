import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../../Icon'
import { SchemaFields } from '../SchemaForm'
import { ChoiceSelect, Section, TextInput } from '../fields'
import { comparePlaceholders, withKeys, withoutKey } from './workerFormUtils'
import './workerForms.css'

/*
 * Pieces the worker forms share: a picker that falls back to free text, the bar that matches placeholders with their
 * values, a note box, and the "Other settings" section that keeps fields the form does not draw reachable.
 */

/** A drop-down over the values the worker's configuration offers, or a text box when it offers none. */
export function EnumOrText({ id, options, value, onChange, placeholder, disabled = false, ariaLabel, mono = true }) {
  if (options.length > 0)
    return <ChoiceSelect id={id} value={value} onChange={onChange} options={options} placeholder={placeholder} disabled={disabled} ariaLabel={ariaLabel} />

  return <TextInput id={id} value={typeof value === 'string' ? value : undefined} onChange={onChange} placeholder={placeholder} disabled={disabled} mono={mono} />
}

EnumOrText.propTypes = {
  id: PropTypes.string,
  options: PropTypes.arrayOf(PropTypes.string).isRequired,
  value: PropTypes.any,
  onChange: PropTypes.func.isRequired,
  placeholder: PropTypes.string,
  disabled: PropTypes.bool,
  ariaLabel: PropTypes.string,
  mono: PropTypes.bool,
}

/** A short info or warning line. */
export function Note({ tone = 'info', icon, children }) {
  return (
    <div className={`wkf-note is-${tone}`}>
      <Icon name={icon ?? (tone === 'warning' ? 'warning' : 'info')} size={16} />
      <span>{children}</span>
    </div>
  )
}

Note.propTypes = { tone: PropTypes.oneOf(['info', 'warning']), icon: PropTypes.string, children: PropTypes.node }

/**
 * The placeholders a text uses next to the values given for them: each used name as a chip (filled ones ticked, missing
 * ones a one-click "add" button) and the values nothing uses, flagged with a remove button. `format` draws a name the way
 * the text writes it (@id, {{name}}).
 */
export function PlaceholderBar({ used, values, onChange, format, disabled = false, sourceLabel }) {
  const { t } = useTranslation('workerForms')
  const { missing, unused } = comparePlaceholders(used, values)
  const missingSet = new Set(missing.map(m => m.toLowerCase()))

  if (used.length === 0 && unused.length === 0) return null

  return (
    <div className="wkf-ph">
      {used.length > 0 && (
        <div className="wkf-ph-row">
          <span className="wkf-ph-label">{t('placeholders.found', { source: sourceLabel })}</span>
          <div className="wkf-ph-chips">
            {used.map(name => (missingSet.has(name.toLowerCase()) ? (
              <button
                type="button"
                key={name}
                className="wkf-ph-chip is-missing"
                disabled={disabled}
                title={t('placeholders.addOne', { name: format(name) })}
                onClick={() => onChange(withKeys(values, [name]))}
              >
                <Icon name="add" size={14} />{format(name)}
              </button>
            ) : (
              <span key={name} className="wkf-ph-chip is-ok" title={t('placeholders.hasValue')}>
                <Icon name="check" size={14} />{format(name)}
              </span>
            )))}
          </div>
          {missing.length > 1 && !disabled && (
            <button type="button" className="wkf-link" onClick={() => onChange(withKeys(values, missing))}>
              {t('placeholders.addAll', { count: missing.length })}
            </button>
          )}
        </div>
      )}
      {unused.length > 0 && (
        <div className="wkf-ph-row is-warning">
          <span className="wkf-ph-label"><Icon name="warning" size={14} />{t('placeholders.unused', { source: sourceLabel })}</span>
          <div className="wkf-ph-chips">
            {unused.map(name => (
              <span key={name} className="wkf-ph-chip is-unused">
                {format(name)}
                {!disabled && (
                  <button type="button" onClick={() => onChange(withoutKey(values, name))} title={t('placeholders.remove', { name })} aria-label={t('placeholders.remove', { name })}>
                    <Icon name="close" size={13} />
                  </button>
                )}
              </span>
            ))}
          </div>
        </div>
      )}
    </div>
  )
}

PlaceholderBar.propTypes = {
  used: PropTypes.arrayOf(PropTypes.string).isRequired,
  values: PropTypes.object,
  onChange: PropTypes.func.isRequired,
  format: PropTypes.func.isRequired,
  disabled: PropTypes.bool,
  sourceLabel: PropTypes.string,
}

/** Fields of the schema the form does not draw itself (a newer worker may add some), so nothing is out of reach. */
export function OtherSettings({ schema, data, onChange, disabled = false, drawn }) {
  const { t } = useTranslation('workerForms')
  const lowerDrawn = drawn.map(d => d.toLowerCase())
  const rest = Object.keys(schema?.properties ?? {}).filter(name => !lowerDrawn.includes(name.toLowerCase()))

  if (rest.length === 0) return null

  const filled = rest.some(name => Object.keys(data ?? {}).some(k => k.toLowerCase() === name.toLowerCase()))

  return (
    <Section title={t('other.title')} icon="tune" hint={t('other.hint')} defaultOpen={filled}>
      <SchemaFields schema={schema} data={data} onChange={onChange} disabled={disabled} only={rest} />
    </Section>
  )
}

OtherSettings.propTypes = {
  schema: PropTypes.object,
  data: PropTypes.object,
  onChange: PropTypes.func.isRequired,
  disabled: PropTypes.bool,
  drawn: PropTypes.arrayOf(PropTypes.string).isRequired,
}
