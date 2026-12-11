import { createPortal } from 'react-dom'
import PropTypes from 'prop-types'

/**
 * Renders a dialog on the page itself. A dialog inside a panel that clips or transforms its content (the
 * builder's bottom panel) would otherwise be cut to that panel.
 */
function ModalPortal({ children }) {
  return createPortal(children, document.body)
}

ModalPortal.propTypes = { children: PropTypes.node }

export default ModalPortal
