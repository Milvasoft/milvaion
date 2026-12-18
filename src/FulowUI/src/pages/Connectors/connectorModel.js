// Helpers for connector definitions, kept apart from the page so they can be tested.

export const hasSecretUrl = (definition) => (definition?.baseUrl || '').startsWith('${secret.')

// A starting input for an action: every property of its schema with an empty value of its type.
export function sampleInput(schema) {
  const input = {}

  for (const [name, property] of Object.entries(schema?.properties || {})) {
    const type = Array.isArray(property?.type) ? property.type[0] : property?.type
    const required = (schema.required || []).includes(name)

    if (!required) continue

    if (property?.enum?.length) input[name] = property.enum[0]
    else if (type === 'integer' || type === 'number') input[name] = 0
    else if (type === 'boolean') input[name] = false
    else if (type === 'array') input[name] = []
    else if (type === 'object') input[name] = {}
    else input[name] = ''
  }

  return input
}

// What a job of the HTTP worker carries to run the action.
export const jobDataFor = (connection, action, version, input) => ({
  connector: { connection, action, version },
  input
})

// Fields of the auth scheme a connection uses.
export const authOf = (definition, key) => (definition?.auth || []).find(a => a.key === key) || null

// An OAuth 2 sign-in: the server signs the connection in with its own client for the provider.
export const isSignIn = (auth) => Boolean(auth?.provider)

// The provider's name as people know it.
export const providerName = (provider) => ({ google: 'Google', meta: 'Facebook', microsoft: 'Microsoft' })[String(provider || '').toLowerCase()] || provider

// The outcome the API put in the query when it sent the user back from a sign-in; null when there is none.
export const signInResultOf = (search) => {
  const params = new URLSearchParams(search || '')
  const status = params.get('oauth')
  if (status !== 'connected' && status !== 'failed') return null
  return { connected: status === 'connected', text: params.get(status === 'connected' ? 'connection' : 'message') || '' }
}

// The query without the sign-in outcome, so a reload does not show it again.
export const withoutSignInResult = (search) => {
  const params = new URLSearchParams(search || '')
  for (const name of ['oauth', 'connection', 'message']) params.delete(name)
  const rest = params.toString()
  return rest ? `?${rest}` : ''
}
