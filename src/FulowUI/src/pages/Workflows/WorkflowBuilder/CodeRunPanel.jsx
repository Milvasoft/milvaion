import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router-dom'
import Icon from '../../../components/Icon'
import StepDataView from './StepDataView'

/** Beside the code of a step in the full-window editor: test the step and see what it returned last. */
function CodeRunPanel({ onTest, testing, stepRun, sampleState, resultFields }) {
  const { t } = useTranslation('builder')

  return (
    <div className="wfb-code-run">
      <div className="wfb-code-run-head">
        <strong><Icon name="output" size={16} /> {t('panel.output')}</strong>
        {onTest && (
          <button type="button" className="btn btn-primary btn-sm" onClick={onTest} disabled={testing} title={t('test.stepTitleHint')}>
            <Icon name={testing ? 'hourglass_empty' : 'play_arrow'} size={16} /> {testing ? t('test.testing') : t('test.step')}
          </button>
        )}
      </div>
      <div className="wfb-code-run-body" aria-live="polite">
        {stepRun?.error && <pre className="wfb-code-run-error">{stepRun.error}</pre>}
        <StepDataView stepKey={null} resultFields={resultFields} stepRun={stepRun} sampleState={sampleState} view="json" />
        {stepRun?.occurrenceId && <Link to={`/occurrences/${stepRun.occurrenceId}`} target="_blank" rel="noopener">{t('test.openLogs')}</Link>}
      </div>
    </div>
  )
}

CodeRunPanel.propTypes = { onTest: PropTypes.func, testing: PropTypes.bool, stepRun: PropTypes.object, sampleState: PropTypes.string, resultFields: PropTypes.array }

export default CodeRunPanel
