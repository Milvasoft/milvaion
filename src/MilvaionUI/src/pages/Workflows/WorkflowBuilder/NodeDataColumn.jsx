import { Link } from 'react-router-dom'
import { Trans, useTranslation } from 'react-i18next'
import Icon from '../../../components/Icon'
import { formatDate } from '../../../utils/dateUtils'

const VIEWS = ['schema', 'table', 'json']

/** Says which run the sample values come from. They are never examples. */
function SampleSource({ sample, workflowId }) {
  const { t } = useTranslation('builder')

  if (!sample.run) return null

  const values = { id: sample.run.id.substring(0, 8), version: sample.run.workflowVersion, date: sample.run.startTime ? formatDate(sample.run.startTime, 'lll') : '' }

  return (
    <div className="wfb-sample-source">
      <span>
        <Trans
          t={t}
          i18nKey={sample.run.startTime ? 'data.sampleFromDated' : 'data.sampleFrom'}
          values={values}
          components={{ runlink: <Link to={`/workflows/${workflowId}/runs/${sample.run.id}`} target="_blank" rel="noreferrer" /> }}
        />
      </span>
      <button type="button" onClick={sample.reload} title={t('data.reload')} aria-label={t('data.reload')}>
        <Icon name="refresh" size={14} />
      </button>
    </div>
  )
}

/** A side column of the step panel. Collapsed it is a narrow rail with its title. */
function NodeDataColumn({ title, icon, side, open, onToggle, view, onViewChange, sample, workflowId, children }) {
  const { t, i18n } = useTranslation('builder')
  const lower = title.toLocaleLowerCase(i18n.language)
  if (!open) {
    return (
      <button type="button" className={`wfb-node-rail wfb-node-rail--${side}`} onClick={onToggle} title={t('data.show', { title: lower })}>
        <Icon name={icon} size={16} />
        <span>{title}</span>
      </button>
    )
  }

  return (
    <div className={`wfb-node-col wfb-node-col--${side}`}>
      <div className="wfb-config-header">
        <h3><Icon name={icon} size={18} /> {title}</h3>
        <button type="button" className="wfb-config-close" onClick={onToggle} title={t('data.hide', { title: lower })}>
          <Icon name={side === 'input' ? 'chevron_left' : 'chevron_right'} size={20} />
        </button>
      </div>

      <div className="wfb-data-views" role="group" aria-label={t('data.viewLabel', { title })}>
        {VIEWS.map(v => (
          <button
            key={v}
            type="button"
            className={view === v ? 'is-active' : ''}
            aria-pressed={view === v}
            onClick={() => onViewChange(v)}
          >
            {t(`data.views.${v}`)}
          </button>
        ))}
      </div>

      <div className="wfb-config-body">
        <SampleSource sample={sample} workflowId={workflowId} />
        {children}
      </div>
    </div>
  )
}

export default NodeDataColumn
