import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import { changeText, diffValueText, isEmptyDiff } from './workflowDiff'
import './WorkflowDiffView.css'

function Value({ value }) {
  const { text, full } = diffValueText(value)

  return <code className={value === undefined || value === null ? 'wfdiff-none' : ''} title={full}>{text}</code>
}

Value.propTypes = { value: PropTypes.any }

function Fields({ fields }) {
  const { t } = useTranslation('workflows')

  return (
    <div className="wfdiff-fields">
      {fields.map(field => (
        <div key={field.field} className="wfdiff-field">
          <span className="wfdiff-name">{field.field}</span>
          <Value value={field.from} />
          <span className="wfdiff-arrow" aria-label={t('diff.becomes')}>→</span>
          <Value value={field.to} />
        </div>
      ))}
    </div>
  )
}

Fields.propTypes = { fields: PropTypes.array.isRequired }

/** What differs between two versions of a workflow, as the API reports it. */
function WorkflowDiffView({ diff }) {
  const { t } = useTranslation('workflows')

  if (!diff) return null
  if (isEmptyDiff(diff)) return <p className="wfdiff-empty">{t('diff.empty')}</p>

  return (
    <div className="wfdiff">
      {diff.settings?.length > 0 && (
        <section>
          <h4>{t('diff.settings')}</h4>
          <Fields fields={diff.settings} />
        </section>
      )}

      {diff.steps?.length > 0 && (
        <section>
          <h4>{t('diff.steps')}</h4>
          {diff.steps.map(step => (
            <div key={step.stepId} className={`wfdiff-step is-${step.change}`}>
              <div className="wfdiff-step-head">
                <span className={`wfdiff-change is-${step.change}`}>{changeText(step.change)}</span>
                <strong>{step.stepName || step.key}</strong>
                {step.key && <code>{step.key}</code>}
              </div>
              {step.change === 'changed' && step.fields?.length > 0 && <Fields fields={step.fields} />}
            </div>
          ))}
        </section>
      )}

      {diff.edges?.length > 0 && (
        <section>
          <h4>{t('diff.connections')}</h4>
          {diff.edges.map((edge, index) => (
            <div key={index} className="wfdiff-edge">
              <span className={`wfdiff-change is-${edge.change}`}>{changeText(edge.change)}</span>
              <code>{edge.sourceKey}{edge.sourcePort ? `:${edge.sourcePort}` : ''}</code>
              <span className="wfdiff-arrow" aria-hidden="true">→</span>
              <code>{edge.targetKey}</code>
            </div>
          ))}
        </section>
      )}
    </div>
  )
}

WorkflowDiffView.propTypes = { diff: PropTypes.object }

export default WorkflowDiffView
