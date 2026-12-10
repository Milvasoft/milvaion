import { describe, it, expect } from 'vitest'
import { parseCurl, parseQueryString, splitUrlQuery, tokenizeShell } from './httpCurl'

describe('tokenizeShell', () => {
  it('handles quotes, escapes and line continuations', () => {
    expect(tokenizeShell(`curl -H 'A: b c' \\\n  -d "x=\\"1\\"" url`)).toEqual(['curl', '-H', 'A: b c', '-d', 'x="1"', 'url'])
  })

  it('handles Windows cmd continuations and ANSI-C quoting', () => {
    expect(tokenizeShell('curl ^\r\n "u" --data-raw $\'a\\nb\'')).toEqual(['curl', 'u', '--data-raw', 'a\nb'])
  })
})

describe('splitUrlQuery / parseQueryString', () => {
  it('splits and decodes', () => {
    expect(splitUrlQuery('https://x.io/a?b=1&c=hello%20world&d#frag')).toEqual({ base: 'https://x.io/a', query: { b: '1', c: 'hello world', d: '' } })
    expect(parseQueryString('a=1+2&=x')).toEqual({ a: '1 2' })
  })
})

describe('parseCurl', () => {
  it('reads a simple GET with query and headers', () => {
    const { data, error } = parseCurl("curl 'https://api.example.com/users?page=2&size=10' -H 'Accept: application/json'")
    expect(error).toBeUndefined()
    expect(data).toEqual({
      url: 'https://api.example.com/users',
      method: 'GET',
      headers: { Accept: 'application/json' },
      queryParameters: { page: '2', size: '10' },
    })
  })

  it('turns a JSON body into a Json body and drops Content-Type', () => {
    const { data } = parseCurl(`curl -X POST https://x.io/items -H "Content-Type: application/json" -d '{"name":"a","n":1}'`)
    expect(data.method).toBe('POST')
    expect(data.headers).toBeUndefined()
    expect(data.body).toEqual({ type: 'Json', content: { name: 'a', n: 1 } })
  })

  it('keeps a non-default JSON content type as override', () => {
    const { data } = parseCurl(`curl https://x.io -H 'content-type: application/vnd.api+json' --data-raw '{"a":1}'`)
    expect(data.body).toEqual({ type: 'Json', content: { a: 1 }, contentTypeOverride: 'application/vnd.api+json' })
  })

  it('defaults to POST with data and reads form data', () => {
    const { data } = parseCurl('curl https://x.io/login -d "user=a%40b.c" -d pass=secret')
    expect(data.method).toBe('POST')
    expect(data.body).toEqual({ type: 'FormUrlEncoded', formData: { user: 'a@b.c', pass: 'secret' } })
  })

  it('maps -u to Basic and Bearer headers to Bearer', () => {
    expect(parseCurl('curl -u me:pw https://x.io').data.authentication).toEqual({ type: 'Basic', credential: 'me', secret: 'pw' })
    const bearer = parseCurl("curl https://x.io -H 'Authorization: Bearer abc.def'").data
    expect(bearer.authentication).toEqual({ type: 'Bearer', credential: 'abc.def' })
    expect(bearer.headers).toBeUndefined()
    const basic = parseCurl("curl https://x.io -H 'Authorization: Basic bWU6cHc='").data
    expect(basic.authentication).toEqual({ type: 'Basic', credential: 'me', secret: 'pw' })
  })

  it('reads multipart forms and flags files', () => {
    const { data, warnings } = parseCurl("curl https://x.io/up -F 'title=Hi' -F 'file=@/tmp/a.png;type=image/png'")
    expect(data.body).toEqual({
      type: 'Multipart',
      formData: { title: 'Hi' },
      files: [{ fieldName: 'file', fileName: 'a.png', contentType: 'image/png' }],
    })
    expect(warnings).toContain('filesNeedContent')
  })

  it('reads settings flags, combined short flags and attached values', () => {
    const { data } = parseCurl("curl -sSLk -XPUT --compressed -m 12.5 -A 'Bot/1' -b 'a=1; b=2' --url https://x.io/p")
    expect(data).toMatchObject({
      url: 'https://x.io/p',
      method: 'PUT',
      ignoreSslErrors: true,
      acceptEncoding: ['gzip', 'deflate', 'br'],
      timeoutSeconds: 13,
      userAgent: 'Bot/1',
      cookies: { a: '1', b: '2' },
    })
  })

  it('puts data in the query with -G and adds a scheme when missing', () => {
    const { data } = parseCurl('curl -G example.com/search -d q=milvaion')
    expect(data).toEqual({ url: 'https://example.com/search', method: 'GET', queryParameters: { q: 'milvaion' } })
  })

  it('reports a missing URL', () => {
    expect(parseCurl('curl -X POST').error).toBe('noUrl')
    expect(parseCurl('   ').error).toBe('empty')
  })
})
