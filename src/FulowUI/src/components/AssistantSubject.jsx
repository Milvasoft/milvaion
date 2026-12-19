import { useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from './Icon'
import assistantService from '../services/assistantService'
import { subjectIcon, subjectSections } from '../utils/assistantSubject'
import { visible } from '../utils/assistantText'

/** What a question is about (a report, logs or an execution), as a card: its title, and its content when it is opened. */
function AssistantSubject({ file, conversationId }) {
  const { t } = useTranslation('assistant')
  const [open, setOpen] = useState(false)
  const [sections, setSections] = useState(null)
  const [failed, setFailed] = useState(false)
  const ready = !!file.id && !!conversationId

  const toggle = () => {
    setOpen(o => !o)
    if (open || sections || !ready) return

    setFailed(false)
    assistantService.getAttachment(conversationId, file.id)
      .then(blob => blob.text())
      .then(text => setSections(subjectSections(text)))
      .catch(() => setFailed(true))
  }

  return (
    <div className={`as-subject${open ? ' is-open' : ''}`}>
      <button type="button" className="as-subject-head" onClick={toggle} disabled={!ready} aria-expanded={open}>
        <span className="as-subject-icon"><Icon name={subjectIcon(file.mediaType)} size={18} /></span>
        <span className="as-subject-title">
          <b>{file.name}</b>
          <small>{open ? t('subject.hide') : t('subject.show')}</small>
        </span>
        <Icon name="expand_more" size={18} className="as-subject-chevron" />
      </button>
      {open && (
        <div className="as-subject-body">
          {failed && <p className="as-note">{t('subject.loadFailed')}</p>}
          {!failed && !sections && <p className="as-note">{t('common:state.loading')}</p>}
          {sections?.map(section => (
            <section key={section.name}>
              <h4>{t(`subject.sections.${section.name.replace(' ', '_')}`)}</h4>
              <pre>{visible(section.text)}</pre>
            </section>
          ))}
        </div>
      )}
    </div>
  )
}

AssistantSubject.propTypes = {
  file: PropTypes.shape({ id: PropTypes.string, name: PropTypes.string.isRequired, mediaType: PropTypes.string.isRequired }).isRequired,
  conversationId: PropTypes.string
}

export default AssistantSubject
