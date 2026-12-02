import { UserManager, WebStorageStateStore } from 'oidc-client-ts'

const SESSION_KEY = 'oidcSession'
const REFRESH_LOCK = 'milvaion-oidc-refresh'
const PENDING_KEY = 'oidcPendingProvider'

/**
 * Builds the redirect URI for the OIDC flow, honouring the app's base path so it matches whatever
 * is registered in the identity provider.
 */
function redirectPath(suffix) {
  const base = import.meta.env.BASE_URL || '/'
  const prefix = base === '/' ? '' : base.replace(/\/$/, '')
  return `${window.location.origin}${prefix}${suffix}`
}

export const oidcRedirectUri = () => redirectPath('/auth/callback')
export const oidcPostLogoutRedirectUri = () => redirectPath('/login')

let manager = null
let managerKey = null

/**
 * Creates the OIDC UserManager of a provider from the public config returned by the API, and keeps it until
 * another provider is asked for. Returns null when SSO is not configured, so callers can fall back to the local form.
 *
 * @param {{ enabled?: boolean, authority?: string, clientId?: string }} oidc
 */
export function createOidcManager(oidc) {
  if (!oidc?.enabled || !oidc.authority || !oidc.clientId) return null

  const key = `${oidc.authority}|${oidc.clientId}`
  if (manager && managerKey === key) return manager

  managerKey = key
  manager = new UserManager({
    authority: oidc.authority,
    client_id: oidc.clientId,
    redirect_uri: oidcRedirectUri(),
    post_logout_redirect_uri: oidcPostLogoutRedirectUri(),
    response_type: 'code',
    scope: 'openid profile email offline_access',
    userStore: new WebStorageStateStore({ store: window.localStorage }),
    // Renewal runs only from refreshOidcSession. Providers that rotate refresh tokens revoke the whole
    // chain when one is used twice, so a second, timer-driven path would end the session.
    automaticSilentRenew: false,
  })

  return manager
}

/** Starts the redirect sign-in and remembers which provider the callback belongs to. */
export async function startOidcSignIn(oidc) {
  const current = createOidcManager(oidc)
  if (!current) return

  sessionStorage.setItem(PENDING_KEY, oidc.name || '')
  await current.signinRedirect()
}

/** The provider the pending sign-in was started with, or null when it is no longer offered. */
export function takePendingProvider(providers) {
  const name = sessionStorage.getItem(PENDING_KEY)
  sessionStorage.removeItem(PENDING_KEY)

  return providers.find(p => p.name === name) ?? null
}

function readSession() {
  try {
    return JSON.parse(localStorage.getItem(SESSION_KEY))
  } catch {
    return null
  }
}

/** Returns the manager of the stored session, rebuilding it after a page reload. */
export function getOidcManager() {
  return createOidcManager(readSession())
}

/** Marks the current browser session as signed in through the provider. */
export function rememberOidcSession(oidc) {
  localStorage.setItem(SESSION_KEY, JSON.stringify({
    enabled: true,
    authority: oidc.authority,
    clientId: oidc.clientId,
    // A server that does not send the setting predates it; ending the session is the default.
    endProviderSession: oidc.endProviderSession !== false,
  }))
}

export function isOidcSession() {
  return readSession() !== null
}

export function clearOidcSession() {
  const current = getOidcManager()

  localStorage.removeItem(SESSION_KEY)
  current?.removeUser().catch(() => {})
}

/**
 * Exchanges the stored refresh token for new tokens and returns the updated user, or null when the
 * session cannot be renewed. The Web Lock keeps open tabs from spending the same refresh token: a tab
 * that waited for the lock finds the tokens another tab already stored and uses those.
 *
 * @param {string} staleAccessToken the access token the caller holds
 */
export async function refreshOidcSession(staleAccessToken) {
  const current = getOidcManager()

  if (!current) return null

  const renew = async () => {
    const stored = await current.getUser()

    if (stored && !stored.expired && stored.access_token !== staleAccessToken) return stored
    if (!stored?.refresh_token) return null

    return current.signinSilent()
  }

  return navigator.locks ? navigator.locks.request(REFRESH_LOCK, renew) : renew()
}

/**
 * Ends the session at the provider, when the provider is set to: `clearLocal` runs first, then the browser goes to the
 * provider and comes back to the login page. The return address is always this application's own login page, never one
 * from the address or the provider. Resolves to false when nothing was started, so the caller goes to the login page itself.
 *
 * @param {() => void} clearLocal Removes the local session.
 */
export async function endOidcSession(clearLocal) {
  const session = readSession()
  const current = getOidcManager()
  const user = await current?.getUser().catch(() => null)

  clearLocal()

  if (!current || session?.endProviderSession === false || !user?.id_token) return false

  try {
    await current.signoutRedirect({ id_token_hint: user.id_token, post_logout_redirect_uri: oidcPostLogoutRedirectUri() })
    return true
  } catch {
    // A provider without an end-session endpoint, or one that cannot be reached: signed out here only.
    return false
  }
}

/** Best effort: sign-out still completes locally when the provider cannot be reached. */
export async function revokeOidcRefreshToken() {
  await getOidcManager()?.revokeTokens(['refresh_token']).catch(() => {})
}
