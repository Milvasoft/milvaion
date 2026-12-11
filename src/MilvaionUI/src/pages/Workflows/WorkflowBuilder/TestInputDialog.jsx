import { useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../../../components/Icon'
import ModalPortal from '../../../components/ModalPortal'
import RunInputForm from '../../../components/RunInputForm'
import '../../../components/TriggerWorkflowModal.css'

/** Asks for the run input of a test, when the workflow has an input schema. */
function TestInputDialog({ schema, stepName = null, onStart, onCancel }) {
  const { t } = useTranslation('builder')
  const [input, setInput] = useState(null)

  return (
    <ModalPortal>
      <div className="modal-overlay" onClick={onCancel}>
        <div className="modal-content twm-modal" onClick={e => e.stopPropagation()}>
          <div className="modal-header">
            <h2><Icon name="science" size={22} /> {stepName ? t('test.stepTitle', { name: stepName }) : t('test.title')}</h2>
            <button className="modal-close-btn" onClick={onCancel} aria-label={t('common:actions.close')}>
              <Icon name="close" size={20} />
            </button>
          </div>
          <div className="modal-body twm-body">
            <p className="wfb-hint">{t('test.inputHint')}</p>
            <RunInputForm schema={schema} onChange={setInput} />
          </div>
          <div className="modal-footer">
            <button className="wfd-btn" onClick={onCancel}>{t('common:actions.cancel')}</button>
            <button className="wfd-btn wfd-btn-primary" disabled={!input || !!input.error} onClick={() => onStart(input.value)}>
              <Icon name="play_arrow" size={16} /> {t('test.start')}
            </button>
          </div>
        </div>
      </div>
    </ModalPortal>
  )
}

TestInputDialog.propTypes = {
  schema: PropTypes.object,
  stepName: PropTypes.string,
  onStart: PropTypes.func.isRequired,
  onCancel: PropTypes.func.isRequired,
}

export default TestInputDialog
