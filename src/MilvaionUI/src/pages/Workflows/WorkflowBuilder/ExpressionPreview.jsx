import { useMemo } from 'react'
import Icon from '../../../components/Icon'
import useExpressionPreview from './useExpressionPreview'
import { expressionStrings, hasExpression } from './expressions'

const MAX_PREVIEWS = 10
const MAX_VALUE = 300

function valueText(value) {
  const text = typeof value === 'string' ? `"${value}"` : JSON.stringify(value)

  return text.length > MAX_VALUE ? `${text.slice(0, MAX_VALUE)}…` : text
}

const problems = {
  unavailable: 'This server has no expression preview. It needs an API with POST /workflows/expressions/preview.',
  forbidden: 'You do not have permission to preview expressions.',
  failed: 'The preview could not be loaded.',
}

function Row({ template, context, path = null }) {
  // Only the steps the text mentions are sent; a step result can be large.
  const contextJson = useMemo(() => JSON.stringify({
    ...context,
    steps: Object.fromEntries(Object.entries(context.steps).filter(([key]) => template.includes(key))),
  }), [context, template])

  const preview = useExpressionPreview(template, contextJson)

  return (
    <div className={`wfb-preview wfb-preview--${preview.state}`}>
      {path && <code className="wfb-preview-path">{path}</code>}
      {preview.state === 'loading' && <span className="wfb-preview-note">Evaluating…</span>}
      {preview.state === 'value' && (
        <>
          <span className="wfb-preview-value">{valueText(preview.value)}</span>
          <em className={`wfb-schema-field-type wfb-schema-type--${preview.type}`}>{preview.type}</em>
        </>
      )}
      {preview.state === 'error' && (
        <span className="wfb-preview-note"><Icon name="error" size={13} /> {preview.message}</span>
      )}
      {problems[preview.state] && (
        <span className="wfb-preview-note"><Icon name="cloud_off" size={13} /> {problems[preview.state]}</span>
      )}
    </div>
  )
}

/**
 * What one text evaluates to with the data of the last run. Shows nothing for a text without
 * expressions.
 *
 * @param {string} template
 * @param {{run?: object, steps: object}} context
 */
export function TemplatePreview({ template, context }) {
  return hasExpression(template) ? <Row template={template} context={context} /> : null
}

/** Previews of every expression in a JSON value, each under its own path. */
function ValuePreviews({ value, context }) {
  const found = useMemo(() => expressionStrings(value), [value])

  if (found.length === 0) return null

  return (
    <div className="wfb-previews">
      {found.slice(0, MAX_PREVIEWS).map(({ path, template }) => (
        <Row key={path} path={path} template={template} context={context} />
      ))}

      {found.length > MAX_PREVIEWS && (
        <span className="wfb-data-note">{found.length - MAX_PREVIEWS} more expressions are not previewed.</span>
      )}
    </div>
  )
}

export default ValuePreviews
