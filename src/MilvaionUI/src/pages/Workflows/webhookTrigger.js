/** Helpers for the webhook triggers of a workflow. */

import { t } from '../../i18n'
import { apiPublicUrl, basePath, configuredApiUrl } from '../../services/runtimeConfig'

/**
 * The address a webhook is called on. The API answers the path; an absolute address is used as
 * it is, a relative one is put under this dashboard's address.
 */
export function webhookUrl(path, origin, base) {
  if (!path) return ''
  // The dashboard is hosted apart from a public API: the hooks are on the API's address.
  if (origin === undefined && configuredApiUrl()) return apiPublicUrl(path)

  origin ??= window.location.origin
  base ??= basePath()
  if (/^https?:\/\//i.test(path)) return path

  const relative = path.startsWith('/') ? path : `/${path}`

  return `${origin}${relative.startsWith(`${base}/`) ? '' : base}${relative}`
}

/** The form of a trigger as the API takes it, or `{ error }`. */
export function triggerPayload(form) {
  const name = form.name.trim()

  if (!name) return { error: t('workflows:triggers.errors.nameRequired') }
  if (name.length > 100) return { error: t('workflows:triggers.errors.nameTooLong') }

  const wait = form.responseTimeoutSeconds === '' ? null : Number(form.responseTimeoutSeconds)

  if (wait !== null && !(Number.isInteger(wait) && wait >= 1 && wait <= 60)) return { error: t('workflows:triggers.errors.wait') }

  const rate = Number(form.rateLimitPerMinute)

  if (!(Number.isInteger(rate) && rate >= 1 && rate <= 10000)) return { error: t('workflows:triggers.errors.rate') }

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
