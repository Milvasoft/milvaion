import { useMemo, useState } from 'react'
import { useTranslation } from 'react-i18next'
import Icon from '../../../components/Icon'
import { paletteTypes } from '../WorkflowBuilder/nodeCatalog'
import { ADD_STEP_EVENT, NODE_DRAG_TYPE } from '../WorkflowBuilder/nodeDrag'

/**
 * The step types beside the canvas, by category. An item is dragged onto the canvas to add the step where
 * it is dropped, or clicked to add it in the middle of the view.
 */
function StepPalette() {
  const { t, i18n } = useTranslation('workflows')
  const [query, setQuery] = useState('')

  const groups = useMemo(() => {
    const words = query.trim().toLowerCase().split(/\s+/).filter(Boolean)
    const found = paletteTypes().filter(type => {
      const text = `${type.label} ${type.category} ${type.description} ${type.keywords}`.toLowerCase()
      return words.every(word => text.includes(word))
    })

    return [...new Set(found.map(type => type.category))].map(category => ({
      category,
      types: found.filter(type => type.category === category),
    }))
    // The catalog's texts follow the language in use.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [query, i18n.language])

  const onDragStart = (event, type) => {
    event.dataTransfer.setData(NODE_DRAG_TYPE, type.id)
    event.dataTransfer.effectAllowed = 'copy'
  }

  const add = (type) => window.dispatchEvent(new CustomEvent(ADD_STEP_EVENT, { detail: { typeId: type.id } }))

  return (
    <section className="wsx-ex-section wsx-ex-palette">
      <div className="wsx-ex-head">
        <span>{t('workspace.palette.title')}</span>
      </div>
      <div className="wsx-ex-search">
        <Icon name="search" size={16} />
        <input value={query} onChange={e => setQuery(e.target.value)} placeholder={t('workspace.palette.search')} aria-label={t('workspace.palette.search')} />
      </div>
      <div className="wsx-ex-list">
        {groups.map(group => (
          <div key={group.category}>
            <div className="wsx-pal-group">{group.category}</div>
            {group.types.map(type => (
              <button
                key={type.id}
                type="button"
                draggable
                className="wsx-pal-item"
                onDragStart={event => onDragStart(event, type)}
                onClick={() => add(type)}
                title={`${type.description}\n${t('workspace.palette.hint')}`}
              >
                <span className="wsx-pal-icon"><Icon name={type.icon} size={16} /></span>
                <span className="wsx-pal-label">{type.label}</span>
                <Icon name="drag_indicator" size={14} className="wsx-pal-grip" />
              </button>
            ))}
          </div>
        ))}
        {groups.length === 0 && <div className="wsx-empty">{t('workspace.palette.noMatch')}</div>}
      </div>
    </section>
  )
}

export default StepPalette
