import { describe, expect, it } from 'vitest'
import { blocks, inline } from '../utils/assistantMarkdown'

describe('assistant markdown', () => {
  it('reads paragraphs, lists and headings', () => {
    expect(blocks('Two things:\n\n- **Secrets**\n- Docker\n\n## Next\n1. one\n2. two')).toEqual([
      { type: 'p', text: 'Two things:' },
      { type: 'ul', start: 1, items: ['**Secrets**', 'Docker'] },
      { type: 'h', text: 'Next' },
      { type: 'ol', start: 1, items: ['one', 'two'] },
    ])
  })

  it('keeps code blocks as they are', () => {
    expect(blocks('```yaml\nkey: **x**\n```')).toEqual([{ type: 'code', text: 'key: **x**' }])
  })

  it('reads bold, italic and code in a line', () => {
    expect(inline('a **b** `c` *d*')).toEqual([
      { type: 'text', text: 'a ' },
      { type: 'strong', parts: [{ type: 'text', text: 'b' }] },
      { type: 'text', text: ' ' },
      { type: 'code', text: 'c' },
      { type: 'text', text: ' ' },
      { type: 'em', text: 'd' },
    ])
  })

  it('leaves markup and links as text', () => {
    expect(inline('<img src=x onerror=alert(1)> [link](https://evil.example)')).toEqual([{ type: 'text', text: '<img src=x onerror=alert(1)> [link](https://evil.example)' }])
  })
})
