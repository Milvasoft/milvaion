import { describe, it, expect } from 'vitest'
import { groupProblem, level, normalizeName, rateLimitProblem, share } from './limitHelpers'

describe('limitHelpers', () => {
  it('normalizes names like the API', () => {
    expect(normalizeName('  ERP-Api ')).toBe('erp-api')
  })

  it('checks rate limit forms', () => {
    expect(rateLimitProblem({ name: 'erp-api', limit: '600' })).toBeNull()
    expect(rateLimitProblem({ name: 'erp api', limit: '600' })).toBe('name')
    expect(rateLimitProblem({ name: '-x', limit: '600' })).toBe('name')
    expect(rateLimitProblem({ name: 'x', limit: '0' })).toBe('limit')
    expect(rateLimitProblem({ name: 'x', limit: '1.5' })).toBe('limit')
  })

  it('checks concurrency group forms', () => {
    expect(groupProblem({ name: 'db', maxRuns: '5' })).toBeNull()
    expect(groupProblem({ name: 'db', maxRuns: '0' })).toBe('maxRuns')
    expect(groupProblem({ name: '', maxRuns: '5' })).toBe('name')
  })

  it('computes usage share and level', () => {
    expect(share(5, 10)).toBe(0.5)
    expect(share(20, 10)).toBe(1)
    expect(share(1, 0)).toBe(0)
    expect(level(1, 10)).toBe('calm')
    expect(level(8, 10)).toBe('busy')
    expect(level(10, 10)).toBe('full')
  })
})
