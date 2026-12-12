import PropTypes from 'prop-types'
import { allowFieldDrop, fieldReference, insertReference, readFieldDrop } from './expressions'

// Inputs that take text: a field dropped on a number, date or checkbox input could not be stored as an expression.
const TEXT_TYPES = new Set(['text', 'search', 'url', 'email', 'tel', ''])

/**
 * How a box takes a dropped field, from its `data-field-drop`: `path` for a box that holds an expression itself (a
 * JSONata expression, a source path), which gets `steps.<key>.result.<field>`; `off` for one that takes no
 * expression (a name, a number, a key). Any other text box gets `{{ steps.<key>.result.<field> }}`.
 */
const FIELD_DROP = { attribute: 'data-field-drop', path: 'path', off: 'off' }

/** The text box a field is dropped on, or null when it is not one that takes a field. */
function textTarget(element) {
  if (!element || element.disabled || element.readOnly) return null
  if (element.getAttribute?.(FIELD_DROP.attribute) === FIELD_DROP.off) return null
  if (element.tagName === 'TEXTAREA') return element
  if (element.tagName === 'INPUT' && TEXT_TYPES.has((element.getAttribute('type') ?? '').toLowerCase())) return element

  return null
}

/**
 * Sets the value of an input React controls, so that its onChange runs as if it had been typed.
 * React tracks the value it last set; going through the prototype's setter makes it see a change.
 */
function typeInto(element, value) {
  const prototype = element.tagName === 'TEXTAREA' ? window.HTMLTextAreaElement.prototype : window.HTMLInputElement.prototype
  const setter = Object.getOwnPropertyDescriptor(prototype, 'value')?.set

  setter?.call(element, value)
  element.dispatchEvent(new Event('input', { bubbles: true }))
}

const MARK = 'wfb-drop-target'

/**
 * Lets the fields of the Input column be dropped on any text box inside it: the forms built from a worker's schema and
 * the settings of every node. The field goes in where the caret is, otherwise at the end, as
 * `{{ steps.<key>.result.<path> }}` or into the expression the caret is in. Boxes with a drop of their own keep it.
 */
export default function FieldDropZone({ children, className }) {
  const unmark = (event) => event.currentTarget.querySelectorAll(`.${MARK}`).forEach(element => element.classList.remove(MARK))

  return (
    <div
      className={className}
      onDragOver={event => {
        // A box inside with a drop of its own (the JSON view) has taken it.
        if (event.defaultPrevented) return

        const target = textTarget(event.target)

        if (!target) return

        allowFieldDrop(event)
        if (event.defaultPrevented && !target.classList.contains(MARK)) {
          unmark(event)
          target.classList.add(MARK)
        }
      }}
      onDragLeave={event => {
        if (!event.currentTarget.contains(event.relatedTarget)) unmark(event)
      }}
      onDrop={event => {
        unmark(event)
        if (event.defaultPrevented) return

        const target = textTarget(event.target)

        if (!target) return

        const field = readFieldDrop(event)

        if (!field) return

        const value = target.value ?? ''
        const position = target === document.activeElement ? target.selectionStart ?? value.length : value.length
        const next = target.getAttribute(FIELD_DROP.attribute) === FIELD_DROP.path
          ? value.slice(0, position) + fieldReference(field) + value.slice(position)
          : insertReference(value, position, field)

        typeInto(target, next)

        const caret = position + next.length - value.length

        requestAnimationFrame(() => {
          target.focus()
          target.setSelectionRange?.(caret, caret)
        })
      }}
    >
      {children}
    </div>
  )
}

FieldDropZone.propTypes = {
  children: PropTypes.node,
  className: PropTypes.string,
}
