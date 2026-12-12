import { Fragment, useEffect, useId, useRef } from 'react'
import { createPortal } from 'react-dom'
import { useTranslation } from 'react-i18next'
import PropTypes from 'prop-types'
import Icon from '../Icon'
import { SHORTCUT_GROUPS, isMacPlatform, keyLabel } from '../../utils/shortcuts'
import '../Modal.css'
import './CommandPalette.css'

const MAC = isMacPlatform()

function Keys({ keys }) {
  return keys.map((key, i) => <kbd key={i} className="cmdk-kbd">{keyLabel(key, MAC)}</kbd>)
}

/** The list of keyboard shortcuts ("?"). ⌘ is shown on a Mac, Ctrl elsewhere. */
function ShortcutsDialog({ onClose }) {
  const { t } = useTranslation('shortcuts')
  const titleId = useId()
  const closeRef = useRef(null)

  useEffect(() => {
    const back = document.activeElement
    closeRef.current?.focus()

    const onKey = (e) => {
      if (e.key === 'Escape') {
        e.preventDefault()
        onClose()
      }
    }

    document.addEventListener('keydown', onKey)
    return () => {
      document.removeEventListener('keydown', onKey)
      if (back && back.isConnected && typeof back.focus === 'function') back.focus({ preventScroll: true })
    }
  }, [onClose])

  return createPortal(
    <div className="modal-overlay" onMouseDown={(e) => { if (e.target === e.currentTarget) onClose() }}>
      <div
        className="modal-content kbs"
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        onKeyDown={(e) => { if (e.key === 'Tab') { e.preventDefault(); closeRef.current?.focus() } }}
      >
        <div className="modal-header">
          <div className="modal-icon"><Icon name="keyboard" size={28} /></div>
          <h3 className="modal-title" id={titleId}>{t('help.title')}</h3>
          <button type="button" className="modal-close-btn" onClick={onClose} ref={closeRef} aria-label={t('help.close')} title={t('help.close')}>
            <Icon name="close" size={20} />
          </button>
        </div>

        <div className="modal-body">
          <p className="kbs-intro">{t('help.intro')}</p>

          {SHORTCUT_GROUPS.map(group => (
            <section key={group.id} className="kbs-group" aria-label={t(`groups.${group.id}`)}>
              <h4>{t(`groups.${group.id}`)}</h4>
              <dl className="kbs-list">
                {group.shortcuts.map(shortcut => (
                  <div key={shortcut.id} className="kbs-row">
                    <dt>{t(`items.${shortcut.id}`)}</dt>
                    <dd>
                      {shortcut.combos.map((combo, i) => (
                        <Fragment key={i}>
                          {i > 0 && <span>{t('help.or')}</span>}
                          <Keys keys={combo} />
                        </Fragment>
                      ))}
                      {shortcut.then && (
                        <>
                          <span>{t('help.then')}</span>
                          <Keys keys={shortcut.then} />
                        </>
                      )}
                    </dd>
                  </div>
                ))}
              </dl>
            </section>
          ))}
        </div>
      </div>
    </div>,
    document.body,
  )
}

ShortcutsDialog.propTypes = {
  onClose: PropTypes.func.isRequired,
}

export default ShortcutsDialog
