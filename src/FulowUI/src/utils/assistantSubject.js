// What a question asked from a page is about: the server keeps it with the message under one of these types.
export const SUBJECT_TYPES = { report: 'text/x-fulow-report', logs: 'text/x-fulow-logs', execution: 'text/x-fulow-execution' }

const ICONS = { [SUBJECT_TYPES.report]: 'assessment', [SUBJECT_TYPES.logs]: 'subject', [SUBJECT_TYPES.execution]: 'troubleshoot' }

export const isSubject = (mediaType) => mediaType in ICONS
export const subjectIcon = (mediaType) => ICONS[mediaType] ?? 'description'

/** The sections of a subject's text ("## name" and what follows), with JSON laid out to be read. */
export function subjectSections(text) {
  const parts = String(text ?? '').replace(/\r\n/g, '\n').split(/^## (report|values|range|counts|latest lines|execution|exception|job data|result|logs)\n/m)
  const sections = []

  for (let i = 1; i < parts.length; i += 2) sections.push({ name: parts[i], text: readable(parts[i + 1].trim()) })

  return sections
}

function readable(text) {
  if (!/^[[{]/.test(text)) return text

  try {
    return JSON.stringify(JSON.parse(text), null, 2)
  } catch {
    return text
  }
}
