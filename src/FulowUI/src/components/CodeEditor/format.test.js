import { describe, expect, it } from 'vitest'
import { canFormat, formatCode } from './format'

describe('code formatting', () => {
  it('knows which kinds it formats', () => {
    expect(canFormat('html')).toBe(true)
    expect(canFormat('python')).toBe(false)
  })

  it('formats JSON without Prettier', async () => {
    expect(await formatCode('{"a":[1,2]}', 'json')).toBe('{\n  "a": [\n    1,\n    2\n  ]\n}')
  })

  it('formats a page with its script and style', async () => {
    const out = await formatCode('<div><p>x</p></div><script>const a={b:1}</script><style>p{color:red}</style>', 'html')

    expect(out).toContain('const a = { b: 1 };')
    expect(out).toContain('color: red;')
  })

  it('fails with the parser message for broken code', async () => {
    await expect(formatCode('const = ;', 'javascript')).rejects.toThrow()
  })

  it('leaves kinds it does not know alone', async () => {
    expect(await formatCode('x=1', 'python')).toBe('x=1')
  })
})
