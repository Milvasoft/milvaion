import { useEffect, useRef } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import { Compartment, EditorState } from '@codemirror/state'
import {
  EditorView, keymap, lineNumbers, highlightActiveLine, highlightActiveLineGutter, drawSelection, placeholder as placeholderExt,
  rectangularSelection, crosshairCursor, dropCursor,
} from '@codemirror/view'
import { defaultKeymap, history, historyKeymap, indentWithTab } from '@codemirror/commands'
import { bracketMatching, indentOnInput, foldGutter, foldKeymap, syntaxTree } from '@codemirror/language'
import { autocompletion, closeBrackets, closeBracketsKeymap, completionKeymap } from '@codemirror/autocomplete'
import { highlightSelectionMatches, search, searchKeymap } from '@codemirror/search'
import { linter, lintGutter, lintKeymap } from '@codemirror/lint'
import { appEditorTheme, appSyntaxHighlighting } from './theme'
import { loadLanguage } from './languages'

/** Kinds whose parser marks syntax errors well enough to show them. */
const CHECKED_KINDS = new Set(['json', 'javascript', 'typescript', 'css', 'yaml', 'python', 'xml', 'java', 'go', 'csharp'])

/** Marks the error nodes of the syntax tree: missing brackets, stray characters and the like. */
const syntaxErrors = (message) => linter((view) => {
  const found = []
  const length = view.state.doc.length

  syntaxTree(view.state).cursor().iterate((node) => {
    if (found.length < 50 && node.type.isError) {
      const from = Math.min(node.from, length)

      found.push({ from, to: Math.min(Math.max(node.to, from + 1), length), severity: 'error', message })
    }
  })

  return found
}, { delay: 400 })

/**
 * Completions given by the field (`completions`): words such as `fulow.run` that the language does not know. They are
 * offered at any place of the text, besides the language's own.
 */
const extraCompletions = (ref) => EditorState.languageData.of(() => [{
  autocomplete: (context) => {
    const list = ref.current

    if (!list?.length) return null

    const word = context.matchBefore(/[\w$.]+/)

    if (!word || (word.from === word.to && !context.explicit)) return null

    return { from: word.from, options: list, validFor: /^[\w$.]*$/ }
  },
}])

/**
 * CodeMirror 6 editor bound to a string value. Loaded lazily through `LazyCodeEditor`, so CodeMirror never enters the main
 * bundle; each language is a further dynamic import.
 *
 * The value binding is the same as a textarea: `value` in, `onChange(text)` out. Changes made elsewhere (for example in the
 * raw job data JSON) are pushed into the editor without moving the cursor when the text is unchanged.
 */
function CodeEditor({ value = '', onChange, kind = 'text', dialect = '', readOnly = false, placeholder = '', ariaLabel, id, completions, onFormat }) {
  const { t } = useTranslation('components')
  const hostRef = useRef(null)
  const viewRef = useRef(null)
  const onChangeRef = useRef(onChange)
  const completionsRef = useRef(completions)
  const onFormatRef = useRef(onFormat)
  const compartments = useRef({ language: new Compartment(), readOnly: new Compartment() })

  onChangeRef.current = onChange
  completionsRef.current = completions
  onFormatRef.current = onFormat

  // Create the view once
  useEffect(() => {
    const { language, readOnly: readOnlyCompartment } = compartments.current

    const view = new EditorView({
      parent: hostRef.current,
      state: EditorState.create({
        doc: value ?? '',
        extensions: [
          lineNumbers(),
          foldGutter(),
          highlightActiveLineGutter(),
          highlightActiveLine(),
          drawSelection(),
          dropCursor(),
          EditorState.allowMultipleSelections.of(true),
          rectangularSelection(),
          crosshairCursor(),
          highlightSelectionMatches(),
          search({ top: true }),
          lintGutter(),
          history(),
          indentOnInput(),
          bracketMatching(),
          closeBrackets(),
          autocompletion(),
          extraCompletions(completionsRef),
          EditorView.lineWrapping,
          keymap.of([
            { key: 'Shift-Alt-f', run: () => { onFormatRef.current?.(); return !!onFormatRef.current } },
            ...closeBracketsKeymap, ...completionKeymap, ...searchKeymap, ...lintKeymap, ...foldKeymap, ...historyKeymap, ...defaultKeymap, indentWithTab,
          ]),
          appEditorTheme,
          appSyntaxHighlighting,
          placeholderExt(placeholder),
          language.of([]),
          readOnlyCompartment.of([EditorState.readOnly.of(readOnly), EditorView.editable.of(!readOnly)]),
          EditorView.contentAttributes.of({
            ...(ariaLabel ? { 'aria-label': ariaLabel } : {}),
            ...(id ? { id } : {}),
          }),
          EditorView.updateListener.of(update => {
            if (update.docChanged)
              onChangeRef.current?.(update.state.doc.toString())
          }),
        ],
      }),
    })

    viewRef.current = view

    return () => {
      view.destroy()
      viewRef.current = null
    }
    // The view is created once; the effects below keep it in sync with the props.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  // Language (dynamic import per kind)
  useEffect(() => {
    let cancelled = false

    loadLanguage(kind, dialect).then(extension => {
      if (!cancelled && viewRef.current)
        viewRef.current.dispatch({ effects: compartments.current.language.reconfigure(CHECKED_KINDS.has(kind) ? [extension, syntaxErrors(t('codeEditor.syntaxError'))] : extension) })
    }).catch(err => console.error('Failed to load editor language:', err))

    return () => { cancelled = true }
  }, [kind, dialect, t])

  // Read-only
  useEffect(() => {
    viewRef.current?.dispatch({
      effects: compartments.current.readOnly.reconfigure([EditorState.readOnly.of(readOnly), EditorView.editable.of(!readOnly)]),
    })
  }, [readOnly])

  // External value changes
  useEffect(() => {
    const view = viewRef.current
    const text = value ?? ''

    if (view && view.state.doc.toString() !== text)
      view.dispatch({ changes: { from: 0, to: view.state.doc.length, insert: text } })
  }, [value])

  return <div ref={hostRef} className={`code-editor-host${readOnly ? ' is-readonly' : ''}`} data-kind={kind} />
}

CodeEditor.propTypes = {
  value: PropTypes.string,
  onChange: PropTypes.func,
  kind: PropTypes.string,
  dialect: PropTypes.string,
  readOnly: PropTypes.bool,
  placeholder: PropTypes.string,
  ariaLabel: PropTypes.string,
  id: PropTypes.string,
  completions: PropTypes.arrayOf(PropTypes.shape({ label: PropTypes.string.isRequired, type: PropTypes.string, detail: PropTypes.string, info: PropTypes.string })),
  onFormat: PropTypes.func,
}

export default CodeEditor
