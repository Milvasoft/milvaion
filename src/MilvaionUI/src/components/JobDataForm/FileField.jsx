import { useRef, useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../Icon'
import fileService, { downloadFile } from '../../services/fileService'
import { acceptsFile, formatBytes, isFileRef, parseFileRef } from '../../utils/fileRefs'
import { getApiErrorMessage } from '../../utils/errorUtils'
import '../FileList/FileList.css'

/**
 * Job data field marked with [FileInput]: uploads the chosen file and writes its milvaion:// ref as the value. A value
 * that came from elsewhere (a step output expression such as {{steps.export.output.file}}) is shown as it is and can
 * be replaced.
 */
function FileField({ id, value, onChange, hint, disabled = false, ariaLabel, retentionDays }) {
  const { t } = useTranslation('files')
  const input = useRef(null)
  const [progress, setProgress] = useState(null)
  const [error, setError] = useState('')
  const [uploaded, setUploaded] = useState(null)

  const parsed = parseFileRef(value)
  const busy = progress !== null

  const choose = async (event) => {
    const file = event.target.files?.[0]
    event.target.value = ''

    if (!file) return

    if (!acceptsFile(hint?.accept, file)) {
      setError(t('picker.wrongType', { accept: hint.accept }))
      return
    }

    if (hint?.maxSizeMb && file.size > hint.maxSizeMb * 1024 * 1024) {
      setError(t('picker.tooLarge', { size: hint.maxSizeMb }))
      return
    }

    setError('')
    setProgress(0)

    try {
      const response = await fileService.upload(file, { onProgress: setProgress, retentionDays })
      const stored = response?.data

      if (!stored?.ref) throw new Error(t('picker.uploadError'))

      setUploaded(stored)
      onChange(stored.ref)
    } catch (err) {
      setError(getApiErrorMessage(err, t('picker.uploadError')))
    } finally {
      setProgress(null)
    }
  }

  const download = async () => {
    try {
      await downloadFile({ ref: value })
    } catch (err) {
      setError(getApiErrorMessage(err, t('downloadError')))
    }
  }

  const notes = [hint?.accept && t('picker.accept', { accept: hint.accept }), hint?.maxSizeMb && t('picker.maxSize', { size: hint.maxSizeMb })].filter(Boolean)

  return (
    <div className="mfp">
      <input ref={input} id={id} type="file" className="mfp-input" accept={hint?.accept || undefined} onChange={choose} disabled={disabled || busy} aria-label={ariaLabel} tabIndex={-1} />

      <div className="mfp-row">
        {parsed ? (
          <span className="mfp-file" title={value}>
            <Icon name="description" size={15} />
            <span>{parsed.name}</span>
            {uploaded?.id === parsed.id && <span className="mfp-note">{formatBytes(uploaded.size)}</span>}
          </span>
        ) : value ? (
          <span className="mfp-ref" title={value}>{String(value)}</span>
        ) : (
          <span className="mfp-note">{t('picker.drop')}</span>
        )}

        <button type="button" className="btn btn-secondary btn-sm" onClick={() => input.current?.click()} disabled={disabled || busy}>
          <Icon name="upload_file" size={16} />{value ? t('picker.replace') : t('picker.choose')}
        </button>

        {parsed && (
          <button type="button" className="btn btn-secondary btn-sm" onClick={download} disabled={busy} title={t('download')} aria-label={t('download')}>
            <Icon name="download" size={16} />
          </button>
        )}

        {value && !disabled && (
          <button type="button" className="btn btn-secondary btn-sm" onClick={() => { setUploaded(null); onChange(undefined) }} disabled={busy} title={t('picker.clear')} aria-label={t('picker.clear')}>
            <Icon name="close" size={16} />
          </button>
        )}
      </div>

      {parsed && <span className="mfp-ref">{value}</span>}
      {value && !parsed && isFileRef(value) && <span className="mfp-error"><Icon name="warning" size={14} />{t('picker.notRef')}</span>}

      {busy && (
        <>
          <div className="mfp-progress" role="progressbar" aria-valuemin={0} aria-valuemax={100} aria-valuenow={Math.round(progress * 100)}>
            <span style={{ width: `${Math.round(progress * 100)}%` }} />
          </div>
          <span className="mfp-note">{t('picker.uploading', { percent: Math.round(progress * 100) })}</span>
        </>
      )}

      {notes.length > 0 && <span className="mfp-note">{notes.join(' · ')}</span>}
      {error && <span className="mfp-error" role="alert"><Icon name="error" size={14} />{error}</span>}
    </div>
  )
}

FileField.propTypes = {
  id: PropTypes.string,
  value: PropTypes.any,
  onChange: PropTypes.func.isRequired,
  hint: PropTypes.shape({ accept: PropTypes.string, maxSizeMb: PropTypes.number }),
  disabled: PropTypes.bool,
  ariaLabel: PropTypes.string,
  /** Days the upload is kept; 0 keeps it as long as the server allows. The server's default when not set. */
  retentionDays: PropTypes.number,
}

export default FileField
