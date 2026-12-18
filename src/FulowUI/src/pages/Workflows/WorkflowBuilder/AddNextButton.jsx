import { useTranslation } from 'react-i18next'
import Icon from '../../../components/Icon'

/**
 * The plus beside a node output: adds the next step already connected to that output.
 * Always visible while nothing is connected there, otherwise only on hover.
 */
function AddNextButton({ stepId, handleId, label = null, onFailure = false, connected, onAddNext, style }) {
  const { t } = useTranslation('builder')

  if (!onAddNext) return null

  const title = onFailure ? t('addNext.onFailure') : label ? t('addNext.onPort', { port: label }) : t('addNext.next')

  return (
    <button
      data-tour="canvas.add-next"
      type="button"
      className={`wfb-add-next nodrag nopan${connected ? ' is-connected' : ''}`}
      style={style}
      title={title}
      aria-label={title}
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
