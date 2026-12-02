import Icon from '../../../components/Icon'

/**
 * The plus beside a node output: adds the next step already connected to that output.
 * Always visible while nothing is connected there, otherwise only on hover.
 */
function AddNextButton({ stepId, handleId, label = null, connected, onAddNext, style }) {
  if (!onAddNext) return null

  return (
    <button
      type="button"
      className={`wfb-add-next nodrag nopan${connected ? ' is-connected' : ''}`}
      style={style}
      title={label ? `Add a step on ${label}` : 'Add the next step'}
      aria-label={label ? `Add a step on ${label}` : 'Add the next step'}
      onClick={e => {
        e.stopPropagation()

        const rect = e.currentTarget.getBoundingClientRect()

        onAddNext(stepId, handleId, { left: rect.right + 6, top: rect.top })
      }}
    >
      <Icon name="add" size={13} />
    </button>
  )
}

export default AddNextButton
