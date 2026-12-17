import { useCallback, useEffect, useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../Icon'
import Modal from '../Modal'
import { useModal } from '../../hooks/useModal'
import fileService, { downloadFile } from '../../services/fileService'
import { formatBytes } from '../../utils/fileRefs'
import { copyText } from '../../utils/clipboard'
import { formatDateTimeIntl } from '../../i18n/format'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { userCan } from '../../utils/permissions'
import './FileList.css'

/**
 * Files an occurrence or a workflow run wrote: name, size, download, copy ref and, with the delete permission, delete.
 * Renders nothing while there are none, so pages without files look as before. Refreshes when `refreshKey` changes
 * (for example when the occurrence finishes).
 */
function FileList({ occurrenceId, workflowRunId, refreshKey, stepNames, title }) {
  const { t } = useTranslation('files')
  const { modalProps, showConfirm, showError } = useModal()
  const [files, setFiles] = useState([])
  const [error, setError] = useState('')
  const [copied, setCopied] = useState(null)

  const canDelete = userCan('ScheduledJobManagement.Delete') || userCan('WorkflowManagement.Delete')

  const load = useCallback(async () => {
    if (!occurrenceId && !workflowRunId) return

    try {
      const response = await fileService.list({ occurrenceId, workflowRunId })
      setFiles(Array.isArray(response?.data) ? response.data : [])
      setError('')
    } catch (err) {
      setError(getApiErrorMessage(err, t('loadError')))
    }
  }, [occurrenceId, workflowRunId, t])

  useEffect(() => { load() }, [load, refreshKey])

  const download = async (file) => {
    try {
      await downloadFile({ fileId: file.id })
    } catch (err) {
      showError(getApiErrorMessage(err, t('downloadError')))
    }
  }

  const copy = async (file) => {
    try {
      await copyText(file.ref)
      setCopied(file.id)
      setTimeout(() => setCopied(current => (current === file.id ? null : current)), 1500)
    } catch {
      /* the ref is visible in the title */
    }
  }

  const remove = async (file) => {
    if (!await showConfirm(t('deleteMessage', { name: file.name }), t('deleteTitle'), t('delete'))) return

    try {
      await fileService.delete(file.id)
      setFiles(current => current.filter(f => f.id !== file.id))
    } catch (err) {
      showError(getApiErrorMessage(err, t('deleteError')))
    }
  }

  if (!error && files.length === 0) return null

  return (
    <section className="mfl-card" aria-label={title ?? t('title')}>
      <div className="mfl-head">
        <h3><Icon name="attach_file" size={17} />{title ?? t('title')}<span className="mfl-count">{files.length}</span></h3>
      </div>

      {error ? (
        <div className="mfl-error" role="alert"><Icon name="error" size={16} />{error}</div>
      ) : (
        <div className="mfl-scroll">
          <table className="mfl-table">
            <thead>
              <tr>
                <th>{t('columns.name')}</th>
                <th className="is-num">{t('columns.size')}</th>
                {stepNames && <th>{t('columns.step')}</th>}
                <th>{t('columns.created')}</th>
                <th>{t('columns.expires')}</th>
                <th className="is-actions" aria-label={t('download')} />
              </tr>
            </thead>
            <tbody>
              {files.map(file => (
                <tr key={file.id}>
                  <td className="mfl-name" title={file.ref}>
                    <Icon name="description" size={15} />
                    <span>{file.name}</span>
                  </td>
                  <td className="is-num">{formatBytes(file.size)}</td>
                  {stepNames && <td>{(file.workflowStepId && stepNames[file.workflowStepId]) || '—'}</td>}
                  <td>{formatDateTimeIntl(file.creationDate)}</td>
                  <td>{file.expiresAt ? formatDateTimeIntl(file.expiresAt) : t('never')}</td>
                  <td className="is-actions">
                    <button type="button" className="mfl-btn" onClick={() => download(file)} title={t('download')} aria-label={`${t('download')} ${file.name}`}>
                      <Icon name="download" size={16} />
                    </button>
                    <button type="button" className="mfl-btn" onClick={() => copy(file)} title={copied === file.id ? t('refCopied') : t('copyRef')} aria-label={`${t('copyRef')} ${file.name}`}>
                      <Icon name={copied === file.id ? 'check' : 'link'} size={16} />
                    </button>
                    {canDelete && (
                      <button type="button" className="mfl-btn is-danger" onClick={() => remove(file)} title={t('delete')} aria-label={`${t('delete')} ${file.name}`}>
                        <Icon name="delete" size={16} />
                      </button>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      <Modal {...modalProps} />
    </section>
  )
}

FileList.propTypes = {
  occurrenceId: PropTypes.string,
  workflowRunId: PropTypes.string,
  refreshKey: PropTypes.any,
  /** Step id to step name, to show the step column on a workflow run. */
  stepNames: PropTypes.object,
  title: PropTypes.string,
}

export default FileList
