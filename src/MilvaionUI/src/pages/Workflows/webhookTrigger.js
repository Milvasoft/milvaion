/** Helpers for the webhook triggers of a workflow. */

const basePath = () => (window.__MILVAION_CONFIG__?.basePath ?? import.meta.env.VITE_BASE_PATH ?? '').replace(/\/$/, '')

/**
 * The address a webhook is called on. The API answers the path; an absolute address is used as
 * it is, a relative one is put under this dashboard's address.
 */
export function webhookUrl(path, origin = window.location.origin, base = basePath()) {
  if (!path) return ''
  if (/^https?:\/\//i.test(path)) return path

  const relative = path.startsWith('/') ? path : `/${path}`

  return `${origin}${relative.startsWith(`${base}/`) ? '' : base}${relative}`
}

/** The form of a trigger as the API takes it, or `{ error }`. */
export function triggerPayload(form) {
  const name = form.name.trim()

  if (!name) return { error: 'A name is needed.' }
  if (name.length > 100) return { error: 'The name may have at most 100 characters.' }

  const wait = form.responseTimeoutSeconds === '' ? null : Number(form.responseTimeoutSeconds)

  if (wait !== null && !(Number.isInteger(wait) && wait >= 1 && wait <= 60)) return { error: 'The answer can be waited for 1 to 60 seconds, or not at all.' }

  const rate = Number(form.rateLimitPerMinute)

  if (!(Number.isInteger(rate) && rate >= 1 && rate <= 10000)) return { error: 'The rate limit must be 1 to 10000 requests a minute.' }

  return { value: { name, secretName: form.secretName.trim() || null, responseTimeoutSeconds: wait, rateLimitPerMinute: rate } }
}

/** A curl command that calls the webhook, signed when the trigger has a secret. */
export function curlExample(url, signed) {
  if (!signed)
    return `curl -X POST '${url}' -H 'Content-Type: application/json' -d '{}'`

  return [
    "body='{}'; ts=$(date +%s)",
    `sig=$(printf '%s.%s' "$ts" "$body" | openssl dgst -sha256 -hmac "$SECRET" | sed 's/^.* //')`,
    `curl -X POST '${url}' -H 'Content-Type: application/json' -H "X-Milvaion-Timestamp: $ts" -H "X-Milvaion-Signature: sha256=$sig" -d "$body"`,
  ].join('\n')
}
