/**
 * The little Markdown the assistant's answers have, read into plain tokens: blocks (paragraphs, headings, lists, code)
 * and inline parts (text, **bold**, *italic*, `code`). Nothing here is HTML; AssistantMarkdown draws the tokens.
 */

const LIST_ITEM = /^\s*(?:[-*•]|(\d+)[.)])\s+(.*)$/
const HEADING = /^(#{1,6})\s+(.*)$/

/** The answer split into blocks: { type: 'p' | 'h' | 'ul' | 'ol' | 'code', ... }. */
export function blocks(text) {
  const lines = (text || '').split('\n')
  const result = []
  let paragraph = []
  let list = null

  const endParagraph = () => {
    if (paragraph.length) result.push({ type: 'p', text: paragraph.join('\n') })
    paragraph = []
  }

  const endList = () => {
    if (list) result.push(list)
    list = null
  }

  for (let i = 0; i < lines.length; i++) {
    const line = lines[i]

    if (line.trimStart().startsWith('```')) {
      endParagraph()
      endList()

      const code = []
      i++
      while (i < lines.length && !lines[i].trimStart().startsWith('```')) code.push(lines[i++])
      result.push({ type: 'code', text: code.join('\n') })
      continue
    }

    if (!line.trim()) {
      endParagraph()
      endList()
      continue
    }

    const heading = HEADING.exec(line)
    if (heading) {
      endParagraph()
      endList()
      result.push({ type: 'h', text: heading[2] })
      continue
    }

    const item = LIST_ITEM.exec(line)
    if (item) {
      endParagraph()

      const type = item[1] ? 'ol' : 'ul'
      if (list?.type !== type) {
        endList()
        list = { type, start: item[1] ? Number(item[1]) : 1, items: [] }
      }
      list.items.push(item[2])
      continue
    }

    // A line under a list item goes on with it.
    if (list && /^\s{2,}/.test(line)) {
      list.items[list.items.length - 1] += `\n${line.trim()}`
      continue
    }

    endList()
    paragraph.push(line)
  }

  endParagraph()
  endList()

  return result
}

const INLINE = /(`[^`\n]+`|\*\*[^*\n]+\*\*|__[^_\n]+__|\*[^*\n]+\*|_[^_\n]+_)/g

/** The inline parts of a line: { type: 'text' | 'code' | 'strong' | 'em', text, parts }. */
export function inline(text) {
  return text.split(INLINE).filter(Boolean).map(part => {
    if (part.startsWith('`') && part.endsWith('`') && part.length > 2) return { type: 'code', text: part.slice(1, -1) }
    if (part.length > 4 && ((part.startsWith('**') && part.endsWith('**')) || (part.startsWith('__') && part.endsWith('__')))) return { type: 'strong', parts: inline(part.slice(2, -2)) }
    if (part.length > 2 && ((part.startsWith('*') && part.endsWith('*')) || (/^_\S/.test(part) && part.endsWith('_')))) return { type: 'em', text: part.slice(1, -1) }

    return { type: 'text', text: part }
  })
}
