import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { useAssistantDock } from '../contexts/AssistantDockContext'

let lastId = 0

/**
 * Attaches an editor to the docked assistant. The assistant sends what the editor holds with the user's messages and
 * shows a draft it proposes in the editor, through the editor's own checks and change view; the user accepts or
 * discards it from the conversation. Nothing is saved until the editor is saved.
 *
 * `spec`: { kind: 'workflow' | 'form' | 'app', label, getCurrent() → text, onDraft({ content, explanation }) →
 * Promise<{ errors?, summary? }>, onAccept(), onDiscard() }. `attach(extra)` opens the dock with the editor attached;
 * extra overrides the kind (a fix is 'fix', with occurrenceId and stepKey) and may carry a `prompt` to start from.
 */
export default function useAssistantEditor(spec) {
  const { available, attachEditor, detachEditor, editorId } = useAssistantDock()
  const [id] = useState(() => `editor-${++lastId}`)
  const specRef = useRef(spec)

  useLayoutEffect(() => { specRef.current = spec })

  const attach = useCallback((extra = {}) => {
    const { kind, label } = specRef.current

    attachEditor({
      id,
      kind,
      label,
      ...extra,
      getCurrent: () => specRef.current.getCurrent(),
      onDraft: (draft) => specRef.current.onDraft(draft),
      onAccept: () => specRef.current.onAccept(),
      onDiscard: () => specRef.current.onDiscard(),
    })
  }, [attachEditor, id])

  const detach = useCallback(() => detachEditor(id), [detachEditor, id])

  // An editor that closes takes its drafts with it.
  useEffect(() => () => detachEditor(id), [detachEditor, id])

  return { available, attached: editorId === id, attach, detach }
}
