import { useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'

/**
 * The models of a connection: one row each, the default one marked. `models` holds the others; `onChange` gets
 * { defaultModel, models }. A first model becomes the default.
 */
function ModelList({ defaultModel, models, onChange }) {
  const { t } = useTranslation('ai')
  const [draft, setDraft] = useState('')
  const all = [...(defaultModel ? [defaultModel] : []), ...models.filter(m => m !== defaultModel)]

  // Several may be pasted at once, one per line or with commas.
  const add = () => {
    const next = [...new Set(draft.split(/[\n,]/).map(m => m.trim()).filter(m => m && !all.includes(m)))]

    setDraft('')
    if (next.length === 0) return
    if (defaultModel) onChange({ defaultModel, models: [...models, ...next] })
    else onChange({ defaultModel: next[0], models: [...models, ...next.slice(1)] })
  }

  const makeDefault = (model) => onChange({ defaultModel: model, models: all.filter(m => m !== model) })

  const remove = (model) => {
    const rest = all.filter(m => m !== model)

    onChange(model === defaultModel ? { defaultModel: rest[0] ?? '', models: rest.slice(1) } : { defaultModel, models: rest.filter(m => m !== defaultModel) })
  }

  return (
    <div className="ai-models">
      {all.length > 0 && (
        <ul className="ai-models-list">
          {all.map(model => (
            <li key={model} className={model === defaultModel ? 'is-default' : ''}>
              <span className="ai-models-name" title={model}>{model}</span>
              {model === defaultModel
                ? <span className="ai-connection-default"><Icon name="star" size={13} filled />{t('connections.models.default')}</span>
                : <button type="button" className="ai-models-make" aria-label={t('connections.models.makeDefaultNamed', { model })} onClick={() => makeDefault(model)}><Icon name="star" size={14} />{t('connections.models.makeDefault')}</button>}
              <button type="button" className="ai-models-remove" title={t('connections.models.remove', { model })} aria-label={t('connections.models.remove', { model })} onClick={() => remove(model)}><Icon name="close" size={16} /></button>
            </li>
          ))}
        </ul>
      )}
      <div className="ai-models-add">
        <input
          id="aiModelAdd"
          type="text"
          className="form-input"
          value={draft}
          placeholder={t('connections.models.placeholder')}
          autoComplete="off"
          spellCheck={false}
          onChange={(e) => setDraft(e.target.value)}
          onBlur={add}
          onKeyDown={(e) => { if (e.key === 'Enter' || e.key === ',') { e.preventDefault(); add() } }}
        />
        <button type="button" className="btn-cancel" onClick={add} disabled={!draft.trim()}><Icon name="add" size={16} /> {t('connections.models.add')}</button>
      </div>
    </div>
  )
}

ModelList.propTypes = { defaultModel: PropTypes.string, models: PropTypes.arrayOf(PropTypes.string).isRequired, onChange: PropTypes.func.isRequired }

export default ModelList
