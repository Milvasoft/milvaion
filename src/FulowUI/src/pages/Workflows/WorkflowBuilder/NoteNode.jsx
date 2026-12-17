import { memo, useEffect, useRef } from 'react'
import { NodeResizeControl } from '@xyflow/react'
import { useTranslation } from 'react-i18next'
import Icon from '../../../components/Icon'
import { NOTE_MIN_HEIGHT, NOTE_MIN_WIDTH } from './notes'

function NoteText({ text, onText, onDone }) {
  const { t } = useTranslation('builder')
  const ref = useRef(null)

  useEffect(() => {
    // After React Flow has placed the note.
    const timer = setTimeout(() => {
      const box = ref.current

      box?.focus({ preventScroll: true })
      box?.setSelectionRange(box.value.length, box.value.length)
    }, 50)

    return () => clearTimeout(timer)
  }, [])

  return (
    <textarea
      ref={ref}
      className="wfb-note-text nodrag nowheel nopan"
      value={text}
      onChange={e => onText(e.target.value)}
      onBlur={onDone}
      onKeyDown={e => {
        if (e.key === 'Escape') { e.stopPropagation(); e.currentTarget.blur() }
      }}
      placeholder={t('note.placeholder')}
      aria-label={t('note.label')}
    />
  )
}

/** A note on the canvas, in the builder and in the read-only views. */
function NoteNode({ id, data, selected }) {
  const { t } = useTranslation('builder')
  const { text, readOnly, editing, onEdit, onEditEnd, onText, onResize, onDelete } = data

  return (
    <div className={`wfb-note${selected ? ' wfb-note--selected' : ''}`} onDoubleClick={readOnly ? undefined : () => onEdit(id)}>
      {editing
        ? <NoteText text={text} onText={value => onText(id, value)} onDone={onEditEnd} />
        : <div className="wfb-note-text nowheel">{text || (!readOnly && <span className="wfb-note-empty">{t('note.empty')}</span>)}</div>}

      {!readOnly && (
        <>
          <button type="button" className="wfb-note-delete nodrag" onClick={() => onDelete(id)} title={t('note.delete')} aria-label={t('note.delete')}>
            <Icon name="close" size={13} />
          </button>
          <NodeResizeControl
            className="wfb-note-resize"
            position="bottom-right"
            minWidth={NOTE_MIN_WIDTH}
            minHeight={NOTE_MIN_HEIGHT}
            onResizeEnd={(_event, { width, height }) => onResize(id, width, height)}
          />
        </>
      )}
    </div>
  )
}

export default memo(NoteNode)
