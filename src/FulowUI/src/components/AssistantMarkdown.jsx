import PropTypes from 'prop-types'
import { visible } from '../utils/assistantText'
import { blocks, inline } from '../utils/assistantMarkdown'

/**
 * The assistant's answer with the little Markdown models write: paragraphs, headings, lists, code blocks, **bold**,
 * *italic* and `code`. The answer is untrusted text, so it becomes React elements only: no HTML, no links, no images.
 */
function AssistantMarkdown({ text }) {
  return <div className="as-md">{blocks(visible(text)).map(renderBlock)}</div>
}

AssistantMarkdown.propTypes = {
  text: PropTypes.string,
}

export default AssistantMarkdown

function renderInline(text) {
  return inline(text).map(function draw(part, index) {
    if (part.type === 'code') return <code key={index}>{part.text}</code>
    if (part.type === 'strong') return <strong key={index}>{part.parts.map(draw)}</strong>
    if (part.type === 'em') return <em key={index}>{part.text}</em>

    return part.text
  })
}

function renderBlock(block, index) {
  switch (block.type) {
    case 'h': return <p key={index} className="as-md-h">{renderInline(block.text)}</p>
    case 'code': return <pre key={index}><code>{block.text}</code></pre>
    case 'ul': return <ul key={index}>{block.items.map((item, i) => <li key={i}>{renderInline(item)}</li>)}</ul>
    case 'ol': return <ol key={index} start={block.start}>{block.items.map((item, i) => <li key={i}>{renderInline(item)}</li>)}</ol>
    default: return <p key={index}>{renderInline(block.text)}</p>
  }
}
