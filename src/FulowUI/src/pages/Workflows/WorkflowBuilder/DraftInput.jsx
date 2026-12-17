import { useEffect, useState } from 'react'

/**
 * A text box whose value is only taken over when it is left or Enter is pressed, for names that
 * other things refer to. `check` says what is wrong with a value, or null; a wrong value is not
 * taken over.
 */
function DraftInput({ value, onCommit, check, ...rest }) {
  const [draft, setDraft] = useState(value)

  useEffect(() => {
    setDraft(value)
  }, [value])

  const problem = draft === value ? null : check?.(draft) ?? null

  const commit = () => {
    if (draft === value) return

    if (problem) setDraft(value)
    else onCommit(draft)
  }

  return (
    <span className="wfb-draft">
      <input
        {...rest}
        className={`wfb-input${problem ? ' is-invalid' : ''}`}
        value={draft}
        onChange={e => setDraft(e.target.value)}
        onBlur={commit}
        onKeyDown={e => {
          if (e.key === 'Enter') commit()
          if (e.key === 'Escape') setDraft(value)
        }}
        spellCheck={false}
      />
      {problem && <span className="wfb-data-note wfb-data-note--problem">{problem}</span>}
    </span>
  )
}

export default DraftInput
