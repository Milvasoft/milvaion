import { HighlightStyle, syntaxHighlighting } from '@codemirror/language'
import { EditorView } from '@codemirror/view'
import { tags } from '@lezer/highlight'

/**
 * Editor chrome and syntax colours built from the app's CSS variables, so the editor follows [data-theme] without being
 * rebuilt. Token colours are mixed with --text-primary: lighter on the dark theme, darker (and readable) on the light one.
 */
const tint = (variable, amount = 78) => `color-mix(in srgb, var(${variable}) ${amount}%, var(--text-primary))`

export const appEditorTheme = EditorView.theme({
  '&': {
    color: 'var(--text-primary)',
    backgroundColor: 'transparent',
    fontSize: 'var(--text-sm, 0.8125rem)',
  },
  '.cm-content': {
    fontFamily: 'var(--font-mono, ui-monospace, SFMono-Regular, Menlo, Consolas, monospace)',
    caretColor: 'var(--accent-color)',
    padding: '8px 0',
  },
  '.cm-scroller': {
    fontFamily: 'var(--font-mono, ui-monospace, SFMono-Regular, Menlo, Consolas, monospace)',
    lineHeight: '1.55',
    overflow: 'auto',
    minHeight: '0',
  },
  '&.cm-focused': { outline: 'none' },
  '.cm-cursor, .cm-dropCursor': { borderLeftColor: 'var(--accent-color)' },
  '&.cm-focused > .cm-scroller > .cm-selectionLayer .cm-selectionBackground, .cm-selectionBackground, .cm-content ::selection': {
    backgroundColor: 'rgba(var(--accent-color-rgb), 0.28)',
  },
  '.cm-activeLine': { backgroundColor: 'rgba(var(--overlay-rgb), 0.035)' },
  '.cm-gutters': {
    backgroundColor: 'transparent',
    color: 'var(--text-muted)',
    borderRight: '1px solid var(--border-color)',
  },
  '.cm-activeLineGutter': { backgroundColor: 'rgba(var(--overlay-rgb), 0.05)', color: 'var(--text-secondary)' },
  '.cm-lineNumbers .cm-gutterElement': { padding: '0 8px 0 10px' },
  '.cm-foldPlaceholder': {
    backgroundColor: 'var(--bg-hover)',
    border: '1px solid var(--border-color)',
    color: 'var(--text-secondary)',
  },
  '.cm-matchingBracket, &.cm-focused .cm-matchingBracket': {
    backgroundColor: 'rgba(var(--accent-color-rgb), 0.2)',
    outline: '1px solid rgba(var(--accent-color-rgb), 0.45)',
  },
  '.cm-placeholder': { color: 'var(--text-muted)' },
  '.cm-tooltip': {
    backgroundColor: 'var(--bg-card, var(--bg-secondary))',
    color: 'var(--text-primary)',
    border: '1px solid var(--border-light, var(--border-color))',
    borderRadius: 'var(--radius-sm, 6px)',
    boxShadow: 'var(--shadow-md)',
  },
  '.cm-tooltip-autocomplete > ul': {
    fontFamily: 'var(--font-mono, ui-monospace, SFMono-Regular, Menlo, Consolas, monospace)',
    maxHeight: '14em',
  },
  '.cm-tooltip-autocomplete > ul > li[aria-selected]': {
    backgroundColor: 'rgba(var(--accent-color-rgb), 0.22)',
    color: 'var(--text-primary)',
  },
  '.cm-completionDetail': { color: 'var(--text-muted)', fontStyle: 'normal' },
  '.cm-completionMatchedText': { textDecoration: 'none', color: 'var(--accent-text, var(--accent-color))', fontWeight: '600' },
})

const appHighlightStyle = HighlightStyle.define([
  { tag: [tags.keyword, tags.operatorKeyword, tags.modifier, tags.controlKeyword], color: 'var(--accent-text, var(--accent-color))', fontWeight: '600' },
  { tag: [tags.string, tags.special(tags.string), tags.regexp], color: tint('--success-color') },
  { tag: [tags.number, tags.bool, tags.null, tags.atom], color: tint('--warning-color') },
  { tag: [tags.comment, tags.lineComment, tags.blockComment], color: 'var(--text-muted)', fontStyle: 'italic' },
  { tag: [tags.function(tags.variableName), tags.function(tags.propertyName)], color: tint('--info-color') },
  { tag: [tags.propertyName, tags.attributeName], color: tint('--info-color', 65) },
  { tag: [tags.typeName, tags.className, tags.tagName], color: tint('--error-color', 70) },
  { tag: [tags.operator, tags.punctuation, tags.bracket], color: 'var(--text-secondary)' },
  { tag: tags.heading, color: 'var(--accent-text, var(--accent-color))', fontWeight: '700' },
  { tag: tags.strong, fontWeight: '700' },
  { tag: tags.emphasis, fontStyle: 'italic' },
  { tag: tags.link, color: tint('--info-color'), textDecoration: 'underline' },
  { tag: [tags.url, tags.monospace], color: tint('--success-color') },
  { tag: tags.invalid, color: 'var(--error-color)' },
])

export const appSyntaxHighlighting = syntaxHighlighting(appHighlightStyle)
