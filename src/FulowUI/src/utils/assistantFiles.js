// Files the user attaches to a message of the assistant. The server reads the type from the content and holds the same
// limits; these only spare a round trip.

export const MAX_FILES = 5
const MB = 1024 * 1024
const IMAGE_TYPES = ['image/png', 'image/jpeg', 'image/gif', 'image/webp']

export const ACCEPT = [...IMAGE_TYPES, 'application/pdf', 'text/*', '.txt,.md,.csv,.tsv,.json,.yaml,.yml,.xml,.log,.sql,.ini,.toml,.env.example,.cs,.js,.ts,.py,.go,.java,.php,.rb,.sh'].join(',')

export const isImage = (type) => IMAGE_TYPES.includes((type || '').toLowerCase())
export const isPdf = (type) => (type || '').toLowerCase() === 'application/pdf'

/** The largest file of a kind, in bytes. */
export const limitFor = (type) => (isImage(type) ? 5 * MB : isPdf(type) ? 10 * MB : 200 * 1024)

export const formatSize = (bytes) => (bytes >= MB ? `${(bytes / MB).toFixed(1)} MB` : `${Math.max(1, Math.round(bytes / 1024))} KB`)

/** The file's content, base64, as the server takes it. */
export const toBase64 = (file) => new Promise((resolve, reject) => {
  const reader = new FileReader()
  reader.onload = () => resolve(String(reader.result).split(',', 2)[1] || '')
  reader.onerror = () => reject(reader.error)
  reader.readAsDataURL(file)
})
