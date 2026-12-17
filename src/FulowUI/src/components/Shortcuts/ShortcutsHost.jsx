import { useCallback, useState } from 'react'
import PropTypes from 'prop-types'
import useGlobalShortcuts from '../../hooks/useGlobalShortcuts'
import CommandPalette from './CommandPalette'
import ShortcutsDialog from './ShortcutsDialog'

/**
 * The keyboard layer of the panel: listens for the shortcuts and shows the command palette and the
 * list of shortcuts. Mounted once, in the layout.
 */
function ShortcutsHost({ paletteOpen, onPaletteOpenChange, showSettings }) {
  const [helpOpen, setHelpOpen] = useState(false)

  const togglePalette = useCallback(() => {
    setHelpOpen(false)
    onPaletteOpenChange(open => !open)
  }, [onPaletteOpenChange])

  const openHelp = useCallback(() => {
    onPaletteOpenChange(false)
    setHelpOpen(true)
  }, [onPaletteOpenChange])

  useGlobalShortcuts({ togglePalette, openHelp, paletteOpen })

  return (
    <>
      {paletteOpen && (
        <CommandPalette
          onClose={() => onPaletteOpenChange(false)}
          onShowShortcuts={openHelp}
          showSettings={showSettings}
        />
      )}
      {helpOpen && <ShortcutsDialog onClose={() => setHelpOpen(false)} />}
    </>
  )
}

ShortcutsHost.propTypes = {
  paletteOpen: PropTypes.bool.isRequired,
  onPaletteOpenChange: PropTypes.func.isRequired,
  showSettings: PropTypes.bool,
}

export default ShortcutsHost
