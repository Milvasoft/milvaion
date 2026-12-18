import { useEffect, useRef } from 'react'
import PropTypes from 'prop-types'
import { EditorState, RangeSet, StateEffect, StateField } from '@codemirror/state'
import {
  Decoration, EditorView, GutterMarker, gutter, highlightActiveLine, highlightActiveLineGutter, drawSelection, keymap, lineNumbers,
} from '@codemirror/view'
import { defaultKeymap, history, historyKeymap, indentWithTab } from '@codemirror/commands'
import { foldGutter, foldKeymap, indentOnInput } from '@codemirror/language'
import { appEditorTheme, appSyntaxHighlighting } from '../../../components/CodeEditor/theme'
import { loadLanguage } from '../../../components/CodeEditor/languages'
import '../../../components/CodeEditor/CodeEditor.css'

/** The lines with a problem: marked in the gutter, tinted, and named in the marker's tooltip. */
const setProblems = StateEffect.define()

class ProblemMarker extends GutterMarker {
  constructor(message) {
    super()
    this.message = message
  }

  eq(other) { return other.message === this.message }

  toDOM() {
    const dot = document.createElement('span')

    dot.className = 'wfb-yaml-marker'
    dot.title = this.message
    dot.textContent = '●'

    return dot
  }
}

const problemLine = Decoration.line({ class: 'wfb-yaml-problem-line' })

const problemsField = StateField.define({
  create: () => ({ lines: Decoration.none, markers: RangeSet.empty }),
  update(value, tr) {
    let next = { lines: value.lines.map(tr.changes), markers: value.markers.map(tr.changes) }

    for (const effect of tr.effects) {
      if (!effect.is(setProblems)) continue

      const byLine = new Map()

      for (const problem of effect.value) {
        const number = Math.min(Math.max(problem.line ?? 1, 1), tr.state.doc.lines)

        byLine.set(number, [...(byLine.get(number) ?? []), problem.message])
      }

      const sorted = [...byLine.entries()].sort((a, b) => a[0] - b[0])
      const lines = sorted.map(([number]) => problemLine.range(tr.state.doc.line(number).from))
      const markers = sorted.map(([number, messages]) => new ProblemMarker(messages.join('\n')).range(tr.state.doc.line(number).from))

      next = { lines: Decoration.set(lines), markers: RangeSet.of(markers) }
    }

    return next
  },
  provide: field => EditorView.decorations.from(field, value => value.lines),
})

const problemGutter = gutter({
  class: 'wfb-yaml-gutter',
  markers: view => view.state.field(problemsField).markers,
})

/**
 * The YAML of a workflow in CodeMirror, with the lines that have a problem marked. `value` in, `onChange(text)` out, as
 * the app's other code editor; a value set from outside replaces the text only when it differs. `tour` names the box
 * that is typed in for guided tours.
 */
function YamlCodeEditor({ value, onChange, problems = [], ariaLabel, tour }) {
  const hostRef = useRef(null)
  const viewRef = useRef(null)
  const onChangeRef = useRef(onChange)

  onChangeRef.current = onChange

  useEffect(() => {
    const view = new EditorView({
      parent: hostRef.current,
      state: EditorState.create({
        doc: value ?? '',
        extensions: [
          lineNumbers(),
          problemGutter,
          foldGutter(),
          highlightActiveLineGutter(),
          highlightActiveLine(),
          drawSelection(),
          history(),
          indentOnInput(),
          keymap.of([...foldKeymap, ...historyKeymap, ...defaultKeymap, indentWithTab]),
          appEditorTheme,
          appSyntaxHighlighting,
          problemsField,
          EditorView.contentAttributes.of({ ...(ariaLabel ? { 'aria-label': ariaLabel } : {}), ...(tour ? { 'data-tour': tour } : {}) }),
          EditorView.updateListener.of(update => {
            if (update.docChanged) onChangeRef.current?.(update.state.doc.toString())
          }),
        ],
      }),
    })

    viewRef.current = view

    loadLanguage('yaml').then(extension => {
      if (viewRef.current === view) view.dispatch({ effects: StateEffect.appendConfig.of(extension) })
    }).catch(() => {})

    return () => {
      view.destroy()
      viewRef.current = null
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  useEffect(() => {
    const view = viewRef.current

    if (view && view.state.doc.toString() !== (value ?? ''))
      view.dispatch({ changes: { from: 0, to: view.state.doc.length, insert: value ?? '' } })
  }, [value])

  useEffect(() => {
    viewRef.current?.dispatch({ effects: setProblems.of(problems) })
  }, [problems])

  return <div ref={hostRef} className="code-editor-host wfb-yaml-host" data-kind="yaml" />
}

YamlCodeEditor.propTypes = {
  value: PropTypes.string,
  onChange: PropTypes.func,
  problems: PropTypes.arrayOf(PropTypes.shape({ line: PropTypes.number, message: PropTypes.string })),
  ariaLabel: PropTypes.string,
  tour: PropTypes.string,
}

export default YamlCodeEditor
