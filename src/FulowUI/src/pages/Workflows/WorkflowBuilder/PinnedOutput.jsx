import { useEffect, useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../../../components/Icon'
import InfoTip from '../../../components/InfoTip'
import { MAX_PIN_LENGTH, canBePinned } from './pins'

/**
 * The pinned output of a step: test runs take it as the step's result instead of running the step. It is pinned from
 * the last run's output or typed, and kept in this browser only.
 *
 * @param {object} step
 * @param {*} pinned The pinned output, undefined when there is none.
 * @param {*} lastOutput The step's output in the last run, undefined when it did not run.
 * @param {(value: *) => void} onPin Pins a value; undefined unpins.
 */
function PinnedOutput({ step, pinned, lastOutput, onPin }) {
  const { t } = useTranslation('builder')
  const [text, setText] = useState(() => (pinned === undefined ? '' : JSON.stringify(pinned, null, 2)))
  const [error, setError] = useState(null)

  // Pinned or unpinned elsewhere (another tab, the canvas menu).
  useEffect(() => {
    setText(pinned === undefined ? '' : JSON.stringify(pinned, null, 2))
    setError(null)
  }, [pinned])

  if (!canBePinned(step)) return null

  const apply = () => {
    if (!text.trim()) {
      onPin(undefined)
      return
    }

    try {
      const value = JSON.parse(text)

      if (text.length > MAX_PIN_LENGTH) {
        setError(t('pin.tooLarge'))
        return
      }

      setError(null)
      onPin(value)
    } catch (err) {
      setError(err.message)
    }
  }

  return (
    <div className={`wfb-pin${pinned !== undefined ? ' is-pinned' : ''}`}>
      <div className="wfb-pin-head">
        <label><InfoTip text={t('pin.hint')} />{t('pin.title')}</label>
        {pinned === undefined && lastOutput !== undefined && (
          <button type="button" className="wfb-pin-btn" data-tour="step.pin" onClick={() => onPin(lastOutput)} title={t('pin.fromLastTitle')}>
            <Icon name="push_pin" size={14} /> {t('pin.fromLast')}
          </button>
        )}
        {pinned !== undefined && (
          <button type="button" className="wfb-pin-btn" data-tour="step.pin" onClick={() => onPin(undefined)}>
            <Icon name="keep_off" size={14} /> {t('pin.unpin')}
          </button>
        )}
      </div>
      <textarea
        className="wfb-input wfb-pin-text"
        rows={pinned === undefined ? 2 : 6}
        spellCheck={false}
        value={text}
        placeholder={t('pin.placeholder')}
        onChange={e => setText(e.target.value)}
        onBlur={apply}
        aria-label={t('pin.title')}
        data-field-drop="off"
      />
      {error && <span className="wfb-hint wfb-hint--problem" role="alert">{error}</span>}
      {pinned !== undefined && !error && <span className="wfb-hint">{t('pin.active')}</span>}
    </div>
  )
}

PinnedOutput.propTypes = {
  step: PropTypes.object.isRequired,
  pinned: PropTypes.any,
  lastOutput: PropTypes.any,
  onPin: PropTypes.func.isRequired,
}

export default PinnedOutput
