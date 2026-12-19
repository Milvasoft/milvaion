import { useRef, useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from './Icon'
import './FilePicker.css'

/** Picks one file from the computer: a button and the file's name, in place of the browser's own file input. */
function FilePicker({ id, accept, onPick, disabled = false }) {
  const { t } = useTranslation('components')
  const input = useRef(null)
  const [name, setName] = useState('')

  const pick = (event) => {
    const file = event.target.files?.[0]
    event.target.value = ''
    if (!file) return
    setName(file.name)
    onPick(file)
  }

  return (
    <div className="mv-file">
      <input ref={input} type="file" accept={accept} onChange={pick} hidden />
      <button id={id} type="button" className="btn btn-secondary btn-sm" onClick={() => input.current?.click()} disabled={disabled}>
        <Icon name="upload_file" size={16} />{t('filePicker.choose')}
      </button>
      <span className="mv-file-name" title={name || undefined}>{name || t('filePicker.none')}</span>
    </div>
  )
}

FilePicker.propTypes = {
  id: PropTypes.string,
  accept: PropTypes.string,
  onPick: PropTypes.func.isRequired,
  disabled: PropTypes.bool
}

export default FilePicker
