import { FILE_HINT_KEYWORD, normalizeFileHint } from '../../utils/fileRefs'
import { orderedProperties } from '../../utils/schemaOrder'

// Parse JSON Schema properties into a flat field descriptor list.
// Nested objects are flattened as dotted paths (e.g. complexProp.title).
export function parseSchemaFields(schemaJson, prefix = '', depth = 0) {
  const schema = depth === 0
    ? (() => { try { return typeof schemaJson === 'string' ? JSON.parse(schemaJson) : schemaJson } catch { return null } })()
    : schemaJson
  const props = schema?.properties
  if (!props) return []
  const fields = []
  for (const [key, def] of orderedProperties(schema)) {
    const fullKey = prefix ? `${prefix}.${key}` : key
    fields.push({
      name: fullKey,
      type: def.type || 'any',
      description: def.description || '',
      format: def.format || '',
      enum: def.enum || null,
      // [FileInput] fields: the step input offers a file picker for them.
      file: normalizeFileHint(def[FILE_HINT_KEYWORD]),
      depth,
    })
    if (def.type === 'object' && def.properties)
      fields.push(...parseSchemaFields(def, fullKey, depth + 1))
  }
  return fields
}
