// A link from data (a notification's action link, for example) is opened only when it is http(s): a javascript: or
// data: URL in window.open would run in the panel's origin, with its tokens.
export function safeLink(link, base = globalThis.location?.origin ?? 'http://localhost') {
  if (typeof link !== 'string' || link.trim() === '') return null

  try {
    const url = new URL(link.trim(), base)

    return url.protocol === 'http:' || url.protocol === 'https:' ? url.href : null
  } catch {
    return null
  }
}
