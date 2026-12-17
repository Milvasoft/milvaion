import { useEffect, useRef } from 'react'
import { useNavigate } from 'react-router-dom'
import {
  createSequenceTracker,
  isEditableTarget,
  isHelpShortcut,
  isMacPlatform,
  paletteShortcutKind,
  shouldTogglePalette,
  isSearchShortcut,
} from '../utils/shortcuts'
import { COMMANDS, hasCommand } from '../utils/appCommands'

/** A dialog is on screen: the page's shortcuts wait until it closes. */
function isDialogOpen() {
  return !!document.querySelector('.modal-overlay, [aria-modal="true"]')
}

const isVisible = (element) => element.getClientRects().length > 0 && getComputedStyle(element).visibility !== 'hidden'

/** The first search box of the page that can be typed into (marked with data-page-search). */
function findPageSearch() {
  return [...document.querySelectorAll('[data-page-search]')]
    .find(element => !element.disabled && !element.readOnly && isVisible(element)) ?? null
}

/**
 * The panel's keyboard shortcuts, in one listener:
 * Ctrl+Shift+K (⌘⇧K) opens or closes the command palette on every page, and so does Ctrl+K (⌘K)
 * except in the workflow builder, which keeps Ctrl+K for its add-step panel (the builder registers
 * COMMANDS.addWorkflowStep while it is on screen; its other keys - Ctrl+S, Ctrl+Z ... - are its own
 * and never touched here). The others count only outside text fields and while no dialog is open:
 * "/" focuses the page's search box, "?" lists the shortcuts and "g" then a letter goes to a page
 * (utils/shortcuts GO_TARGETS).
 */
export default function useGlobalShortcuts({ togglePalette, openHelp, paletteOpen }) {
  const navigate = useNavigate()
  const latest = useRef({ togglePalette, openHelp, navigate, paletteOpen })

  useEffect(() => {
    latest.current = { togglePalette, openHelp, navigate, paletteOpen }
  })

  useEffect(() => {
    const mac = isMacPlatform()
    const sequence = createSequenceTracker()

    const onKeyDown = (event) => {
      // A key that only composes a character (Japanese, Chinese input) is not a shortcut.
      if (event.isComposing || event.keyCode === 229) return

      const paletteKind = paletteShortcutKind(event, mac)
      if (paletteKind) {
        sequence.reset()
        const builderActive = hasCommand(COMMANDS.addWorkflowStep)
        if (shouldTogglePalette(paletteKind, { builderActive, paletteOpen: latest.current.paletteOpen })) {
          event.preventDefault()
          latest.current.togglePalette()
        }
        return
      }

      if (event.defaultPrevented || isEditableTarget(event.target) || isDialogOpen()) {
        sequence.reset()
        return
      }

      if (event.ctrlKey || event.metaKey || event.altKey) {
        sequence.reset()
        return
      }

      if (isHelpShortcut(event)) {
        event.preventDefault()
        sequence.reset()
        latest.current.openHelp()
        return
      }

      if (isSearchShortcut(event)) {
        sequence.reset()
        const box = findPageSearch()
        if (box) {
          event.preventDefault()
          box.focus()
          box.select?.()
        }
        return
      }

      if (event.repeat) return

      const step = sequence.press(event.key)
      if (step?.type === 'go') {
        event.preventDefault()
        latest.current.navigate(step.to)
      }
    }

    document.addEventListener('keydown', onKeyDown)
    return () => document.removeEventListener('keydown', onKeyDown)
  }, [])
}
