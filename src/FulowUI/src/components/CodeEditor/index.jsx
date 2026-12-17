import { lazy, Suspense, useCallback, useEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../Icon'
import { canFormat, formatCode } from './format'
import './CodeEditor.css'

const CodeEditor = lazy(() => import('./CodeEditor'))

/**
 * Code editor, loaded on demand. Until CodeMirror arrives a plain textarea with the same value binding is
 * shown, so the field is usable straight away.
 *
 * A bar in the corner formats the text (Shift+Alt+F) for the kinds Prettier knows, and opens the editor over the whole
 * window (Escape closes it). `aside` is shown next to the editor while it is open that way, such as a live preview.
 */
function LazyCodeEditor({ value = '', onChange, kind = 'text', dialect = '', readOnly = false, placeholder = '', ariaLabel, id, completions, aside, title, expandLabel }) {
  const { t } = useTranslation('components')
  const [expanded, setExpanded] = useState(false)
  const [formatError, setFormatError] = useState('')
  const valueRef = useRef(value)
  const errorTimer = useRef(null)

  valueRef.current = value

  const formattable = !readOnly && !!onChange && canFormat(kind)

  const format = useCallback(async () => {
    try {
      const formatted = await formatCode(valueRef.current ?? '', kind)

      setFormatError('')
      if (formatted !== valueRef.current) onChange?.(formatted)
    } catch (error) {
      setFormatError(String(error?.message ?? error).split('\n')[0])
      clearTimeout(errorTimer.current)
      errorTimer.current = setTimeout(() => setFormatError(''), 6000)
    }
  }, [kind, onChange])

  useEffect(() => () => clearTimeout(errorTimer.current), [])

  useEffect(() => {
    if (!expanded) return undefined

    const onKey = (e) => {
      if (e.key === 'Escape' && !e.defaultPrevented && !document.querySelector('.cm-panel.cm-search:focus-within')) {
        e.stopPropagation()
        setExpanded(false)
      }
    }

    window.addEventListener('keydown', onKey, true)

    return () => window.removeEventListener('keydown', onKey, true)
  }, [expanded])

  const editor = (
    <div className={`code-editor${readOnly ? ' is-readonly' : ''}${expanded ? ' is-expanded' : ''}`}>
      <div className="code-editor-bar">
        {expanded && title && <span className="code-editor-title">{title}</span>}
        {formatError && <span className="code-editor-bar-error" role="alert" title={formatError}>{formatError}</span>}
        {formattable && (
          <button type="button" className="code-editor-bar-btn" onClick={format} title={t('codeEditor.formatHint')} aria-label={t('codeEditor.format')}>
            <Icon name="format_align_left" size={15} />{expanded && <span>{t('codeEditor.format')}</span>}
          </button>
        )}
        <button type="button" className="code-editor-bar-btn" onClick={() => setExpanded(e => !e)}
          title={expanded ? t('codeEditor.collapse') : t('codeEditor.expand')} aria-label={expanded ? t('codeEditor.collapse') : t('codeEditor.expand')} aria-pressed={expanded}>
          <Icon name={expanded ? 'close_fullscreen' : 'open_in_full'} size={15} />{expanded && <span>{t('codeEditor.collapse')}</span>}
        </button>
      </div>
      <div className="code-editor-main">
        <div className="code-editor-pane">
          <Suspense
            fallback={
              <textarea
                className="code-editor-fallback"
                id={id}
                value={value ?? ''}
                onChange={e => onChange?.(e.target.value)}
                readOnly={readOnly}
                placeholder={placeholder || t('codeEditor.loading')}
                aria-label={ariaLabel}
                spellCheck={false}
                rows={6}
              />
            }
          >
            <CodeEditor
              value={value ?? ''}
              onChange={onChange}
              kind={kind}
              dialect={dialect}
              readOnly={readOnly}
              placeholder={placeholder}
              ariaLabel={ariaLabel}
              id={id}
              completions={completions}
              onFormat={formattable ? format : undefined}
            />
          </Suspense>
        </div>
        {expanded && aside && <div className="code-editor-aside">{aside}</div>}
      </div>
    </div>
  )

  // Open over the whole window: put on the page body, so no panel or dialog clips it.
  if (expanded) {
    return (
      <>
        <div className="code-editor-placeholder" aria-hidden="true" />
        {createPortal(<div className="code-editor-backdrop" role="dialog" aria-modal="true" aria-label={title || ariaLabel}>{editor}</div>, document.body)}
      </>
    )
  }

  return expandLabel ? (
    <>
      {editor}
      <button type="button" className="code-editor-open" onClick={() => setExpanded(true)}><Icon name="open_in_full" size={15} /> {expandLabel}</button>
    </>
  ) : editor
}

LazyCodeEditor.propTypes = {
  value: PropTypes.string,
  onChange: PropTypes.func,
  kind: PropTypes.string,
  dialect: PropTypes.string,
  readOnly: PropTypes.bool,
  placeholder: PropTypes.string,
  ariaLabel: PropTypes.string,
  id: PropTypes.string,
  completions: PropTypes.array,
  aside: PropTypes.node,
  title: PropTypes.string,
  expandLabel: PropTypes.string,
}

export default LazyCodeEditor
