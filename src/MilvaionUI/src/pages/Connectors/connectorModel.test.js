import { describe, expect, it } from 'vitest'
import { authOf, hasSecretUrl, jobDataFor, sampleInput } from './connectorModel'

describe('connector model', () => {
  it('fills the required fields of a schema only', () => {
    const schema = {
      type: 'object',
      required: ['channel', 'count', 'kind', 'tags', 'chat'],
      properties: {
        channel: { type: 'string' },
        count: { type: 'integer' },
        kind: { enum: ['a', 'b'] },
        tags: { type: 'array' },
        chat: { type: ['string', 'integer'] },
        optional: { type: 'string' }
      }
    }

    expect(sampleInput(schema)).toEqual({ channel: '', count: 0, kind: 'a', tags: [], chat: '' })
    expect(sampleInput(null)).toEqual({})
  })

  it('knows connectors whose address is a secret', () => {
    expect(hasSecretUrl({ baseUrl: '${secret.url}' })).toBe(true)
    expect(hasSecretUrl({ baseUrl: 'https://slack.com/api' })).toBe(false)
    expect(hasSecretUrl({})).toBe(false)
  })

  it('builds the job data of an action', () => {
    expect(jobDataFor('ops', 'sendMessage', 1, { text: 'hi' })).toEqual({ connector: { connection: 'ops', action: 'sendMessage', version: 1 }, input: { text: 'hi' } })
    expect(authOf({ auth: [{ key: 'token' }] }, 'token')).toEqual({ key: 'token' })
    expect(authOf({ auth: [] }, 'token')).toBeNull()
  })
})
