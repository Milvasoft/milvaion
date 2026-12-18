import api from './api'
import { t } from '../i18n'
import { clearOidcSession, endOidcSession, isOidcSession, refreshOidcSession, revokeOidcRefreshToken } from './oidcClient'

const TOKEN_KEY = 'accessToken'
const REFRESH_TOKEN_KEY = 'refreshToken'
const USER_KEY = 'user'
const DEVICE_ID_KEY = 'deviceId'

class AuthService {
  constructor() {
    this.deviceId = this.getOrCreateDeviceId()
  }

  getOrCreateDeviceId() {
    let deviceId = localStorage.getItem(DEVICE_ID_KEY)
    if (!deviceId) {
      deviceId = `web-${Date.now()}-${Math.random().toString(36).substr(2, 9)}`
      localStorage.setItem(DEVICE_ID_KEY, deviceId)
    }
    return deviceId
  }

  /** twoFactorCode: a code of the authenticator app or a recovery code, for the second call of an account that needs one. */
  async login(username, password, twoFactorCode) {
    try {
      const response = await api.post('/account/login', {
        userName: username,
        password: password,
        deviceId: this.deviceId,
        ...(twoFactorCode ? { twoFactorCode } : {})
      })

      if (response.isSuccess && response.data?.twoFactorRequired)
        return { success: false, twoFactorRequired: true }

      if (response.isSuccess && response.data) {
        const { token, id } = response.data

          this.setTokens(token.accessToken, token.refreshToken)
          clearOidcSession()

          const user = {
            id,
            username
          }
          localStorage.setItem(USER_KEY, JSON.stringify(user))

        return {
          success: true,
          user
        }
      }

      return {
        success: false,
        message: response.messages?.[0]?.message || t('shared:auth.loginFailed')
      }
    } catch (error) {
      console.error('Login error:', error)
      return {
        success: false,
        message: error.response?.data?.messages?.[0]?.message || t('shared:auth.loginNetworkError')
      }
    }
  }

  isOidcSession() {
    return isOidcSession()
  }

  async refreshOidcToken() {
    try {
      const user = await refreshOidcSession(this.getAccessToken())

      if (!user?.access_token) {
        return false
      }

      this.setTokens(user.access_token, user.refresh_token)

      return true
    } catch (error) {
      console.error('OIDC token refresh error:', error)
      return false
    }
  }

  async refreshToken() {
    if (this.isOidcSession()) {
      return this.refreshOidcToken()
    }

    try {
      const refreshToken = this.getRefreshToken()
      const user = this.getCurrentUser()

      if (!refreshToken || !user) {
        return false
      }

      // Fix: Correct endpoint path to match backend route
      const response = await api.post('/account/login/refresh', {
        userName: user.username,
        refreshToken: refreshToken,
        deviceId: this.deviceId
      })

      if (response.isSuccess && response.data) {
        const { token } = response.data

        this.setTokens(token.accessToken, token.refreshToken)

        return true
      }

      return false
    } catch (error) {
      console.error('Token refresh error:', error)
      return false
    }
  }

  clearAuth() {
    localStorage.removeItem(TOKEN_KEY)
    localStorage.removeItem(REFRESH_TOKEN_KEY)
    localStorage.removeItem(USER_KEY)
    clearOidcSession()
  }

  /** Resolves to true when the browser is on its way to the identity provider, which then returns to the login page. */
  async logout() {
    const viaProvider = this.isOidcSession()

    try {
      const user = this.getCurrentUser()
      // A provider session has no local one to end.
      if (user && !this.isOidcSession()) {
        await api.post('/account/logout', {
          userName: user.username,
          deviceId: this.deviceId
        })
      }
    } catch (error) {
      console.error('Logout API error:', error)
    }

    if (!viaProvider) {
      this.clearAuth()
      return false
    }

    await revokeOidcRefreshToken()

    return endOidcSession(() => this.clearAuth())
  }

  setTokens(accessToken, refreshToken) {
    localStorage.setItem(TOKEN_KEY, accessToken)
    localStorage.setItem(REFRESH_TOKEN_KEY, refreshToken)
  }

  getAccessToken() {
    return localStorage.getItem(TOKEN_KEY)
  }

  getRefreshToken() {
    return localStorage.getItem(REFRESH_TOKEN_KEY)
  }

  getCurrentUser() {
    const userStr = localStorage.getItem(USER_KEY)
    if (userStr) {
      try {
        return JSON.parse(userStr)
      } catch {
        return null
      }
    }
    return null
  }

  isAuthenticated() {
    return !!this.getAccessToken()
  }

}

export default new AuthService()
