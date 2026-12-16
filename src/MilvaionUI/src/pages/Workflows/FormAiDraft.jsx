import { useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import AiDraftPanel, { AiChangeList } from '../../components/AiDraft/AiDraftPanel'
import { formDraftDiff } from '../../components/AiDraft/aiDraftDiff'
import { LaidOutForm } from '../PublicPages/FormRenderer'

/**
 * A form drafted with AI from the user's words: the fields of the workflow's input schema and their layout. The draft
 * is shown as a form beside its changes; accepting it puts the layout in the designer and, when its fields differ,
 * saves the workflow's input schema (the form's fields are that schema). The server has checked the draft with the
 * rules a trigger and a workflow save apply.
 */
function FormAiDraft({ schema, layout, onApply }) {
  const { t } = useTranslation('aiDraft')
  const [draft, setDraft] = useState(null)
  const [applyError, setApplyError] = useState('')

  const onDraft = async (result) => {
    let value = null

    try {
      value = JSON.parse(result.content)
    } catch {
      setDraft(null)

      return { errors: [t('notJson')] }
    }

    const diff = formDraftDiff(schema, value)

    setDraft({ value, diff })

    return {
      summary: (
        <div className="fld-ai-summary">
          <AiChangeList items={diff.fields.map(f => ({ id: f.name, change: f.change, label: value.inputSchema?.properties?.[f.name]?.title ?? schema?.properties?.[f.name]?.title ?? f.name }))} />
          <p className="aid-note">{t('formLayout', diff.layout)}</p>
          {diff.schemaChanged && <p className="aid-note aid-note--warn">{t('schemaWillSave')}</p>}
        </div>
      ),
    }
  }

  const accept = async () => {
    if (!draft) return

    setApplyError('')

    try {
      await onApply(draft.value.layout ?? null, draft.diff.schemaChanged ? draft.value.inputSchema : null)
      setDraft(null)
    } catch {
      setApplyError(t('schemaSaveFailed'))
    }
  }

  return (
    <div className="fld-ai">
      <div className="fld-ai-side">
        <AiDraftPanel
          kind="form"
          intro={t('intro.form')}
          getCurrent={() => JSON.stringify({ inputSchema: schema ?? null, layout: layout ?? null })}
          onDraft={onDraft}
          onAccept={accept}
          onDiscard={() => setDraft(null)}
        />
        {applyError && <p className="aid-error" role="alert">{applyError}</p>}
      </div>
      <div className="fld-ai-preview">
        {draft
          ? <LaidOutForm schema={draft.value.inputSchema} layout={draft.value.layout} onSubmit={async () => ({ error: t('previewOnly') })} upload={async () => ({ error: t('previewOnly') })} />
          : <p className="fld-muted">{t('previewEmpty')}</p>}
      </div>
    </div>
  )
}

FormAiDraft.propTypes = {
  schema: PropTypes.object,
  layout: PropTypes.object,
  onApply: PropTypes.func.isRequired,
}

export default FormAiDraft
