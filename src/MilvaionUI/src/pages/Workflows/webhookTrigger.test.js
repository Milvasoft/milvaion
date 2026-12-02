import { describe, expect, it } from 'vitest'
import { curlExample, triggerPayload, webhookUrl } from './webhookTrigger'

describe('a webhook address', () => {
  it('is put under the dashboard address', () => {
    expect(webhookUrl('/hooks/abc', 'https://m.example.com', '/milvaion')).toBe('https://m.example.com/milvaion/hooks/abc')
    expect(webhookUrl('hooks/abc', 'https://m.example.com', '')).toBe('https://m.example.com/hooks/abc')
    expect(webhookUrl('/milvaion/hooks/abc', 'https://m.example.com', '/milvaion')).toBe('https://m.example.com/milvaion/hooks/abc')
    expect(webhookUrl('https://api.example.com/hooks/abc', 'https://m.example.com', '/x')).toBe('https://api.example.com/hooks/abc')
    expect(webhookUrl('', 'https://m.example.com', '')).toBe('')
  })
})

describe('a trigger form', () => {
  const form = { name: ' Orders ', secretName: '', responseTimeoutSeconds: '', rateLimitPerMinute: '60' }

  it('becomes what the API takes', () => {
    expect(triggerPayload(form)).toEqual({ value: { name: 'Orders', secretName: null, responseTimeoutSeconds: null, rateLimitPerMinute: 60 } })
    expect(triggerPayload({ ...form, secretName: 'hook-secret', responseTimeoutSeconds: '30' }).value).toMatchObject({ secretName: 'hook-secret', responseTimeoutSeconds: 30 })
  })

  it('names what is wrong', () => {
    expect(triggerPayload({ ...form, name: ' ' }).error).toBeTruthy()
    expect(triggerPayload({ ...form, responseTimeoutSeconds: '61' }).error).toBeTruthy()
    expect(triggerPayload({ ...form, responseTimeoutSeconds: '1.5' }).error).toBeTruthy()
    expect(triggerPayload({ ...form, rateLimitPerMinute: '0' }).error).toBeTruthy()
  })
})

describe('the curl example', () => {
  it('signs only when there is a secret', () => {
    expect(curlExample('https://x/hooks/a', false)).not.toContain('Signature')
    expect(curlExample('https://x/hooks/a', true)).toContain('X-Milvaion-Signature: sha256=$sig')
  })
})
