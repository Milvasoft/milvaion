import { lazy, Suspense } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import './CodeEditor.css'

const CodeEditor = lazy(() => import('./CodeEditor'))

/**
 * Code editor, loaded on demand. Until CodeMirror arrives a plain textarea with the same value binding is
 * shown, so the field is usable straight away.
 */
function LazyCodeEditor({ value = '', onChange, kind = 'text', dialect = '', readOnly = false, placeholder = '', ariaLabel, id }) {
  const { t } = useTranslation('components')

  return (
    <div className={`code-editor${readOnly ? ' is-readonly' : ''}`}>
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
        />
      </Suspense>
    </div>
  )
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
}

export default LazyCodeEditor
