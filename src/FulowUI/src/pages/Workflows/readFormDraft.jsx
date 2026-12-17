import { AiChangeList } from '../../components/AiDraft/AiDraftCard'
import { formDraftDiff } from '../../components/AiDraft/aiDraftDiff'

/**
 * Reads a form the assistant proposed: the fields of the workflow's input schema and their layout, checked by the
 * server with the rules a trigger and a workflow save apply. Returns the draft with its changes, the problems and the
 * summary shown in the conversation.
 */
export function readFormDraft(draft, { schema, t }) {
  let value = null

  try {
    value = JSON.parse(draft.content)
  } catch {
    return { value: null, errors: [t('notJson')] }
  }

  const diff = formDraftDiff(schema, value)

  return {
    value,
    diff,
    errors: [],
    summary: (
      <div className="fld-ai-summary">
        <AiChangeList items={diff.fields.map(f => ({ id: f.name, change: f.change, label: value.inputSchema?.properties?.[f.name]?.title ?? schema?.properties?.[f.name]?.title ?? f.name }))} />
        <p className="aid-note">{t('formLayout', diff.layout)}</p>
        {diff.schemaChanged && <p className="aid-note aid-note--warn">{t('schemaWillSave')}</p>}
      </div>
    ),
  }
}
