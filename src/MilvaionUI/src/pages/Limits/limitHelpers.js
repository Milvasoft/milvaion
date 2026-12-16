// Windows of a rate limit, in the order of the RateLimitWindow enum of the API.
export const WINDOWS = ['second', 'minute', 'hour', 'day']

export const NAME_PATTERN = /^[a-z0-9][a-z0-9._-]{0,99}$/

/** The name as the API stores it. */
export const normalizeName = (name) => (name ?? '').trim().toLowerCase()

/** What is wrong with a rate limit form, as a key of the validation texts, or null. */
export function rateLimitProblem(form) {
  if (!NAME_PATTERN.test(normalizeName(form.name))) return 'name'

  const limit = Number(form.limit)
  if (!Number.isInteger(limit) || limit < 1 || limit > 100000000) return 'limit'

  return null
}

/** What is wrong with a concurrency group form, or null. */
export function groupProblem(form) {
  if (!NAME_PATTERN.test(normalizeName(form.name))) return 'name'

  const max = Number(form.maxRuns)
  if (!Number.isInteger(max) || max < 1 || max > 10000) return 'maxRuns'

  return null
}

/** Share of a limit in use, 0 to 1, for the usage bar. */
export const share = (used, limit) => (limit > 0 ? Math.min(1, Math.max(0, used / limit)) : 0)

/** Level of a usage bar: calm, busy or full. */
export function level(used, limit) {
  const s = share(used, limit)
  if (s >= 1) return 'full'
  if (s >= 0.8) return 'busy'
  return 'calm'
}
