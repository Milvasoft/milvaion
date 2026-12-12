import { describe, it, expect, vi } from 'vitest'
import { hasCommand, registerCommand, runCommand } from './appCommands'

describe('appCommands', () => {
  it('runs a registered command until it is withdrawn', () => {
    const handler = vi.fn()
    const off = registerCommand('test.one', handler)

    expect(hasCommand('test.one')).toBe(true)
    expect(runCommand('test.one', 1)).toBe(true)
    expect(handler).toHaveBeenCalledWith(1)

    off()
    expect(hasCommand('test.one')).toBe(false)
    expect(runCommand('test.one')).toBe(false)
  })

  it('withdraws only its own handler', () => {
    const first = vi.fn()
    const second = vi.fn()
    const offFirst = registerCommand('test.two', first)
    const offSecond = registerCommand('test.two', second)

    offFirst()
    expect(hasCommand('test.two')).toBe(true)
    runCommand('test.two')
    expect(second).toHaveBeenCalled()
    expect(first).not.toHaveBeenCalled()
    offSecond()
  })

  it('reports a failing command instead of throwing', () => {
    const error = vi.spyOn(console, 'error').mockImplementation(() => {})
    const off = registerCommand('test.three', () => { throw new Error('boom') })
    expect(runCommand('test.three')).toBe(false)
    off()
    error.mockRestore()
  })
})
