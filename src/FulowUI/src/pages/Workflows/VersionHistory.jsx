import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'
import { formatDate } from '../../utils/dateUtils'
import { parseVersions } from './workflowView'

const FAILURE_STRATEGIES = { 0: 'stopOnFirstFailure', 1: 'continueOnFailure' }

/**
 * Earlier versions of a workflow, each with what it held, to compare with the published one or to
 * copy into the draft. Was the version history dialog; the detail page shows it as a tab now.
 */
function VersionHistory({ versions, onCompare, onRestore }) {
  const { t } = useTranslation('workflows')
  const [expanded, setExpanded] = useState({})
  const failureStrategyLabel = (strategy) => FAILURE_STRATEGIES[strategy] ? t(`failureStrategy.${FAILURE_STRATEGIES[strategy]}`) : undefined
  const seconds = (value) => t('common:time.units.sDecimal', { value })
  const parsed = parseVersions(versions)

  if (parsed.length === 0) {
    return <div className="wv-empty"><Icon name="info" size={16} /> {t('detail.versions.empty')}</div>
  }

  return (
    <div className="version-history-list">
      {parsed.map(({ index, version }) => {
        if (!version) {
          return (
            <div key={index} className="version-card error">
              <Icon name="error" size={18} />
              <span>{t('detail.versions.parseFailed', { number: index + 1 })}</span>
            </div>
          )
        }

        const isExpanded = expanded[index] ?? false

        return (
          <div key={index} className="version-card">
            <div className="version-header" onClick={() => setExpanded(prev => ({ ...prev, [index]: !prev[index] }))}>
              <div className="version-header-left">
                <span className="version-number">v{version.version}</span>
                <span className={`version-badge ${version.isActive ? 'version-badge-active' : 'version-badge-inactive'}`}>
                  {version.isActive ? t('common:values.active') : t('common:values.inactive')}
                </span>
              </div>
              <div className="version-header-right">
                <div className="version-actions" onClick={e => e.stopPropagation()}>
                  <button type="button" className="dtl-btn dtl-btn--secondary dtl-btn--sm" data-tour="workflow.compare-version" onClick={() => onCompare(version.version)} title={t('detail.versions.compareTitle')}>
                    <Icon name="difference" size={14} /> {t('detail.versions.compare')}
                  </button>
                  <button type="button" className="dtl-btn dtl-btn--secondary dtl-btn--sm" data-tour="workflow.restore-version" onClick={() => onRestore(version.version)} title={t('detail.versions.restoreTitle')}>
                    <Icon name="restore" size={14} /> {t('detail.restore.action')}
                  </button>
                </div>
                <span className="version-date">{formatDate(version.creationDate)}</span>
                <Icon name={isExpanded ? 'expand_less' : 'expand_more'} size={24} />
              </div>
            </div>

            {isExpanded && (
              <div className="version-content">
                <div className="version-section">
                  <h4><Icon name="info" size={16} /> {t('detail.versions.basicInfo')}</h4>
                  <div className="version-details">
                    {version.name && (
                      <div className="version-row">
                        <strong>{t('detail.versions.name')}</strong> <span>{version.name}</span>
                      </div>
                    )}
                    {version.description && (
                      <div className="version-row">
                        <strong>{t('detail.versions.description')}</strong> <span>{version.description}</span>
                      </div>
                    )}
                    {version.tags && (
                      <div className="version-row">
                        <strong>{t('detail.versions.tags')}</strong>
                        <span className="version-tags">
                          {version.tags.split(',').map((tag, i) => (
                            <span key={i} className="version-tag">{tag.trim()}</span>
                          ))}
                        </span>
                      </div>
                    )}
                  </div>
                </div>

                <div className="version-section">
                  <h4><Icon name="settings" size={16} /> {t('detail.sections.configuration')}</h4>
                  <div className="version-details">
                    <div className="version-row">
                      <strong>{t('detail.versions.failureStrategy')}</strong> <span>{failureStrategyLabel(version.failureStrategy)}</span>
                    </div>
                    <div className="version-row">
                      <strong>{t('detail.versions.maxStepRetries')}</strong> <span>{version.maxStepRetries}</span>
                    </div>
                    <div className="version-row">
                      <strong>{t('detail.versions.timeout')}</strong> <span>{version.timeoutSeconds ? seconds(version.timeoutSeconds) : t('detail.config.noTimeout')}</span>
                    </div>
                    {version.cronExpression && (
                      <div className="version-row">
                        <strong>{t('detail.versions.schedule')}</strong> <span className="version-cron">{version.cronExpression}</span>
                      </div>
                    )}
                    {version.lastScheduledRunAt && (
                      <div className="version-row">
                        <strong>{t('detail.versions.lastScheduled')}</strong> <span>{formatDate(version.lastScheduledRunAt)}</span>
                      </div>
                    )}
                  </div>
                </div>

                <div className="version-section">
                  <h4><Icon name="account_tree" size={16} /> {t('detail.sections.steps', { total: version.steps?.length || 0 })}</h4>
                  {version.steps && version.steps.length > 0 ? (
                    <div className="version-steps-list">
                      {[...version.steps].sort((a, b) => a.order - b.order).map((step, i) => (
                        <div key={i} className="version-step">
                          <div className="version-step-header">
                            <span className="version-step-order">#{step.order}</span>
                            <strong>{step.stepName}</strong>
                            {step.jobName && (
                              <span className="version-step-job">
                                <Icon name="work" size={14} />
                                {step.jobName}
                                {step.jobVersion && (
                                  <span className="job-version-badge">v{step.jobVersion}</span>
                                )}
                              </span>
                            )}
                          </div>
                          <div className="version-step-details">
                            {step.key && (
                              <div className="version-step-row">
                                <Icon name="key" size={14} />
                                <span>{t('detail.versions.key')} <code className="inline-code">{step.key}</code></span>
                              </div>
                            )}
                            {step.delaySeconds > 0 && (
                              <div className="version-step-row">
                                <Icon name="schedule" size={14} />
                                <span>{t('detail.versions.delay', { value: step.delaySeconds })}</span>
                              </div>
                            )}
                            {[[t('detail.versions.dataConfiguration'), step.config], [t('detail.versions.dataInput'), step.input], [t('detail.versions.dataPolicy'), step.policy]]
                              .filter(([, value]) => value != null)
                              .map(([label, value]) => (
                                <div key={label} className="version-step-row version-step-data">
                                  <Icon name="data_object" size={14} />
                                  <div className="version-data-content">
                                    <strong>{t('detail.versions.dataLabel', { label })}</strong>
                                    <pre className="version-json">{JSON.stringify(value, null, 2)}</pre>
                                  </div>
                                </div>
                              ))}
                          </div>
                        </div>
                      ))}
                    </div>
                  ) : (
                    <div className="version-empty">{t('detail.versions.noSteps')}</div>
                  )}
                </div>

                <div className="version-section version-metadata">
                  <h4><Icon name="person" size={16} /> {t('detail.versions.metadata')}</h4>
                  <div className="version-details">
                    <div className="version-row">
                      <strong>{t('detail.versions.createdBy')}</strong> <span>{version.creatorUserName || t('common:state.unknown')}</span>
                    </div>
                    {version.lastModifierUserName && (
                      <>
                        <div className="version-row">
                          <strong>{t('detail.versions.lastModifiedBy')}</strong> <span>{version.lastModifierUserName}</span>
                        </div>
                        {version.lastModificationDate && (
                          <div className="version-row">
                            <strong>{t('detail.versions.modifiedAt')}</strong> <span>{formatDate(version.lastModificationDate)}</span>
                          </div>
                        )}
                      </>
                    )}
                  </div>
                </div>
              </div>
            )}
          </div>
        )
      })}
    </div>
  )
}

export default VersionHistory
