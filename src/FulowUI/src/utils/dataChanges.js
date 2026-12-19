/**
 * Says that something the pages show was changed from elsewhere (the assistant), so that the page that is open reads its
 * data again. Other tabs of this browser hear it too: a published app open beside the designer follows as well.
 */
const CHANNEL = 'fulow.data-changes'

// Several changes of one turn are read once.
const SETTLE_MS = 250

// Tools that only read, or only show something in the conversation.
const READS = /^(get|list|search|summarize|validate|plan|show|open|propose|find|read|describe)_/

const listeners = new Set()
let timer = null

const tell = () => {
  clearTimeout(timer)
  timer = setTimeout(() => listeners.forEach(listener => listener()), SETTLE_MS)
}

const channel = typeof BroadcastChannel === 'undefined' ? null : new BroadcastChannel(CHANNEL)
if (channel) channel.onmessage = tell

export const isChangingTool = (tool) => !!tool && !READS.test(tool)

export function announceDataChange() {
  tell()
  channel?.postMessage('changed')
}

/** Calls the listener after a change; returns how to stop. */
export function onDataChange(listener) {
  listeners.add(listener)

  return () => listeners.delete(listener)
}
