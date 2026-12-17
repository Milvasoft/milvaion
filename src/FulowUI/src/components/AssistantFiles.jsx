import { useEffect, useState } from 'react'
import PropTypes from 'prop-types'
import Icon from './Icon'
import assistantService from '../services/assistantService'
import { formatSize, isImage, isPdf } from '../utils/assistantFiles'

/** An image of the conversation: the local copy while it is new, read from the server once it is stored. */
function Thumb({ file, conversationId }) {
  const [url, setUrl] = useState(file.url || null)

  useEffect(() => {
    if (file.url || !file.id || !conversationId) return undefined

    let objectUrl = null
    let gone = false

    assistantService.getAttachment(conversationId, file.id)
      .then(blob => {
        if (gone || !(blob instanceof Blob)) return
        objectUrl = URL.createObjectURL(blob)
        setUrl(objectUrl)
      })
      .catch(() => {})

    return () => {
      gone = true
      if (objectUrl) URL.revokeObjectURL(objectUrl)
    }
  }, [file.url, file.id, conversationId])

  if (!url) return <span className="as-file-thumb is-loading" aria-hidden="true" />

  return (
    <a className="as-file-thumb" href={url} target="_blank" rel="noreferrer" title={file.name}>
      <img src={url} alt={file.name} />
    </a>
  )
}

Thumb.propTypes = {
  file: PropTypes.object.isRequired,
  conversationId: PropTypes.string,
}

/** The files of a message, or of the message being written (with a button to take each off). */
function AssistantFiles({ files, conversationId, onRemove, removeLabel }) {
  if (!files?.length) return null

  return (
    <div className={`as-files${onRemove ? ' is-pending' : ''}`}>
      {files.map((file, index) => (
        <div key={file.key || file.id || index} className={`as-file${isImage(file.mediaType) ? ' is-image' : ''}`}>
          {isImage(file.mediaType)
            ? <Thumb file={file} conversationId={conversationId} />
            : (
              <span className="as-file-chip" title={file.name}>
                <Icon name={isPdf(file.mediaType) ? 'picture_as_pdf' : 'description'} size={18} />
                <span className="as-file-text">
                  <span className="as-file-name">{file.name}</span>
                  <small>{formatSize(file.size)}</small>
                </span>
              </span>
            )}
          {onRemove && (
            <button type="button" className="as-file-remove" onClick={() => onRemove(file)} title={removeLabel} aria-label={`${removeLabel}: ${file.name}`}>
              <Icon name="close" size={12} />
            </button>
          )}
        </div>
      ))}
    </div>
  )
}

AssistantFiles.propTypes = {
  files: PropTypes.array,
  conversationId: PropTypes.string,
  onRemove: PropTypes.func,
  removeLabel: PropTypes.string,
}

export default AssistantFiles
