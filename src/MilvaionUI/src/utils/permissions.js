import { currentProjectPermissions } from '../services/projectState'

/**
 * What the signed-in user may do, read from the permissions in Milvaion's access token. The API
 * checks every request anyway; this only hides actions that would be refused.
 */

const ROLE_CLAIMS = ['role', 'roles', 'http://schemas.microsoft.com/ws/2008/06/identity/claims/role']
const SUPER_ADMIN = 'App.SuperAdmin'

function decodePayload(token) {
  const part = typeof token === 'string' ? token.split('.')[1] : null

  if (!part) return null

  try {
    const base64 = part.replace(/-/g, '+').replace(/_/g, '/').padEnd(Math.ceil(part.length / 4) * 4, '=')
    const bytes = Uint8Array.from(atob(base64), c => c.charCodeAt(0))

    return JSON.parse(new TextDecoder().decode(bytes))
  } catch {
    return null
  }
}

/** The permissions in a token, or null when it names none (a token of another issuer, or none). */
export function tokenPermissions(token) {
  const payload = decodePayload(token)

  if (!payload) return null

  const values = ROLE_CLAIMS.flatMap(claim => payload[claim] == null ? [] : [].concat(payload[claim]))
    .filter(value => typeof value === 'string')

  return values.length > 0 ? new Set(values) : null
}

/**
 * Whether a token allows a permission such as `WorkflowManagement.Trigger`. A token without
 * Milvaion's permissions (one from an identity provider) is let through: the API decides.
 */
export function allows(token, permission) {
  const permissions = tokenPermissions(token)

  return permissions == null || permissions.has(SUPER_ADMIN) || permissions.has(permission)
}

/**
 * The same for the signed-in user. Once the projects are loaded, the permissions the server
 * reported for the current project decide: a project role counts in its own project only.
 * The key is the one authService stores the token under.
 */
export function userCan(permission) {
  const inProject = currentProjectPermissions()

  if (inProject) return inProject.has(SUPER_ADMIN) || inProject.has(permission)

  try {
    return allows(globalThis.localStorage?.getItem('accessToken'), permission)
  } catch {
    return true
  }
}
