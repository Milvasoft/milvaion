import { describe, expect, it } from 'vitest'
import { sniffLanguage } from './languages'

describe('sniffLanguage', () => {
  it('reads the interpreter from a shebang', () => {
    expect(sniffLanguage('#!/usr/bin/env python3\nprint(1)')).toBe('python')
    expect(sniffLanguage('#!/bin/bash\necho hi')).toBe('shell')
    expect(sniffLanguage('#!/bin/sh')).toBe('shell')
    expect(sniffLanguage('#!/usr/bin/env pwsh')).toBe('powershell')
    expect(sniffLanguage('#!/usr/bin/env node')).toBe('javascript')
  })

  it('returns null without a shebang', () => {
    expect(sniffLanguage('echo hi')).toBeNull()
    expect(sniffLanguage('')).toBeNull()
    expect(sniffLanguage(undefined)).toBeNull()
  })
})
