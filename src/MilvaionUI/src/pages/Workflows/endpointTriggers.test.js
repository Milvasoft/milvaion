import { describe, expect, it } from 'vitest'
import {
  defaultEndpointForm, endpointCurl, endpointFormFromTrigger, endpointPathError, endpointSource, endpointTriggerPayload, endpointUrl,
  normalizePath, openApiFileName, openApiUrl, pathParameters, projectSlug,
} from './endpointTriggers'
import { apiPublicUrl } from '../../services/runtimeConfig'

const toPublic = (path) => apiPublicUrl(path, 'https://api.example.com/milvaion')
const formOf = (changes = {}) => ({ ...defaultEndpointForm(), name: ' Orders ', path: '/orders/{id}/', ...changes })

describe('an endpoint path', () => {
  it('is kept without slashes around it', () => {
    expect(normalizePath(' /orders/{id}/ ')).toBe('orders/{id}')
    expect(pathParameters('orders/{id}/items/{item}')).toEqual(['id', 'item'])
  })

  it('follows the rules of the API', () => {
    expect(endpointPathError('orders/{id}')).toBeNull()
    expect(endpointPathError('v1/orders.list/a_b-c')).toBeNull()
    expect(endpointPathError('')).toBe('endpointPath')
    expect(endpointPathError('a'.repeat(201))).toBe('endpointPath')
    expect(endpointPathError(Array.from({ length: 11 }, () => 'a').join('/'))).toBe('endpointSegments')
    expect(endpointPathError('orders/{1id}')).toBe('endpointSegments')
    expect(endpointPathError('orders/a b')).toBe('endpointSegments')
    expect(endpointPathError('orders/x{id}')).toBe('endpointSegments')
    expect(endpointPathError('orders/{id}/{id}')).toBe('endpointParameterTwice')
    expect(endpointPathError('{id}/orders')).toBe('endpointFixedStart')
  })
})

describe('an endpoint trigger form', () => {
  it('becomes what the API takes', () => {
    expect(endpointTriggerPayload(formOf({ secretName: ' api-key ', summary: ' Get an order ', method: 'get' }))).toEqual({
      value: {
        name: 'Orders', kind: 'Endpoint', isEnabled: true, rateLimitPerMinute: 60, responseTimeoutSeconds: 30, secretName: 'api-key',
        config: { method: 'GET', path: 'orders/{id}', summary: 'Get an order' },
      },
    })
    expect(endpointTriggerPayload(formOf({ responseTimeoutSeconds: '', responseField: 'body' })).value).toMatchObject({ responseTimeoutSeconds: null, secretName: null, config: { responseField: 'body' } })
  })

  it('names what is wrong', () => {
    expect(endpointTriggerPayload(formOf({ name: '' })).error).toBeTruthy()
    expect(endpointTriggerPayload(formOf({ method: 'HEAD' })).error).toBeTruthy()
    expect(endpointTriggerPayload(formOf({ path: '{id}' })).error).toMatch(/fixed segment/)
    expect(endpointTriggerPayload(formOf({ responseTimeoutSeconds: '0' })).error).toBeTruthy()
    expect(endpointTriggerPayload(formOf({ responseField: 'a.b' })).error).toBeTruthy()
    expect(endpointTriggerPayload(formOf({ summary: 'x'.repeat(201) })).error).toBeTruthy()
    expect(endpointTriggerPayload(formOf({ rateLimitPerMinute: '10001' })).error).toBeTruthy()
  })

  it('reads a saved trigger back', () => {
    const form = endpointFormFromTrigger({ name: 'Orders', kind: 'Endpoint', isEnabled: true, rateLimitPerMinute: 10, responseTimeoutSeconds: 20, secretName: 'k', config: { method: 'PUT', path: 'orders/{id}' } })

    expect(form).toMatchObject({ name: 'Orders', rateLimitPerMinute: '10', responseTimeoutSeconds: '20', secretName: 'k', method: 'PUT', path: 'orders/{id}', summary: '', responseField: '' })
  })
})

describe('endpoint addresses', () => {
  it('are under the project on the API', () => {
    expect(endpointUrl('/orders/{id}', 'sales', toPublic)).toBe('https://api.example.com/milvaion/api/v1/endpoints/sales/orders/{id}')
    expect(openApiUrl(toPublic)).toBe('https://api.example.com/milvaion/api/v1/endpoints/openapi.json')
    expect(openApiFileName('sales')).toBe('sales-endpoints.openapi.json')
  })

  it('use the current project, or the default one', () => {
    expect(projectSlug({ current: { slug: 'sales' } })).toBe('sales')
    expect(projectSlug({ current: null })).toBe('default')
  })

  it('are called with curl', () => {
    expect(endpointCurl({ url: 'https://a/x', method: 'GET', secured: false })).toBe("curl -X GET 'https://a/x'")
    expect(endpointCurl({ url: 'https://a/x', method: 'POST', secured: true }))
      .toBe("curl -X POST 'https://a/x' \\\n  -H \"Authorization: Bearer $KEY\" \\\n  -H 'Content-Type: application/json' \\\n  -d '{}'")
  })

  it('are shown in the list', () => {
    expect(endpointSource({ config: { method: 'GET', path: 'orders/{id}' } })).toBe('GET /orders/{id}')
  })
})
