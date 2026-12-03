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
