import axios from 'axios'
import authService from './authService'
import { PROJECT_HEADER, currentProjectSlug } from './projectState'
import { apiLanguage, t } from '../i18n'
import { apiRoot, basePath as runtimeBasePath } from './runtimeConfig'

const basePath = runtimeBasePath()
const loginPath = `${basePath}/login`

const api = axios.create({
  // The API may live on another address than the dashboard (MilvaionConfig apiUrl, see runtimeConfig.js).
  baseURL: import.meta.env.VITE_API_BASE_URL || `${apiRoot()}/api/v1`,
  headers: {
    'Content-Type': 'application/json',
  },
})

let isRefreshing = false
let failedQueue = []

const processQueue = (error, token = null) => {
  failedQueue.forEach(prom => {
    if (error) {
      prom.reject(error)
    } else {
      prom.resolve(token)
    }
  })

  failedQueue = []
}

api.interceptors.request.use(
  (config) => {
    // The API answers (messages, validation errors, enum names) in the language the user chose.
    config.headers['Accept-Language'] = apiLanguage()

    if (config.url?.endsWith('/account/login')) {
      return config
    }

    const token = authService.getAccessToken()
    if (token) {
      config.headers.Authorization = `Bearer ${token}`
    }

    // The project the request works in. A caller may name another one itself (creating an API
    // key in a project chosen in the form); the server checks the user may work there.
    const project = currentProjectSlug()
    if (project && !config.headers[PROJECT_HEADER]) {
      config.headers[PROJECT_HEADER] = project
    }

    return config
  },
  (error) => {
    return Promise.reject(error)
  }
)

api.interceptors.response.use(
  (response) => {
    const data = response.data

    if (data && typeof data.isSuccess === 'boolean' && data.isSuccess === false) {
      const errorMessages = data.messages?.map(m => m.message).join('\n') || t('common:errors.requestFailed')
      const error = new Error(errorMessages)
      error.response = response
      error.isValidationError = true
      error.validationMessages = data.messages
      return Promise.reject(error)
    }

    return data
  },
  async (error) => {
    const originalRequest = error.config

    const status = error.response?.status

    // The local scheme reports an expired token as 419, but a provider-issued token that expired answers
    // 401, so an SSO session gets one refresh attempt on it before being signed out.
    const mayBeExpiredOidcToken = status === 401 && authService.isOidcSession() && !originalRequest._retry

    if (status === 401 && !mayBeExpiredOidcToken) {
      authService.clearAuth()
      if (window.location.pathname !== loginPath) {
        window.location.href = loginPath
      }
      return Promise.reject(error)
    }

    if ((status !== 419 && !mayBeExpiredOidcToken) || originalRequest._retry) {
      return Promise.reject(error)
    }

    if (originalRequest.url === '/account/login' || originalRequest.url === '/account/login/refresh') {
      authService.clearAuth()
      if (window.location.pathname !== loginPath) {
        window.location.href = loginPath
      }
      return Promise.reject(error)
    }

    originalRequest._retry = true

    if (isRefreshing) {
      return new Promise((resolve, reject) => {
        failedQueue.push({ resolve, reject })
      })
        .then(token => {
          originalRequest.headers.Authorization = `Bearer ${token}`
          return api(originalRequest)
        })
        .catch(err => {
          return Promise.reject(err)
        })
    }

    isRefreshing = true

    try {
      const refreshed = await authService.refreshToken()

      if (refreshed) {
        const newToken = authService.getAccessToken()

        originalRequest.headers.Authorization = `Bearer ${newToken}`

        processQueue(null, newToken)

        return api(originalRequest)
      } else {
        processQueue(new Error('Token refresh failed'), null)
          authService.clearAuth()

          if (window.location.pathname !== loginPath) {
            window.location.href = loginPath
          }

          return Promise.reject(error)
      }
    } catch (refreshError) {
      processQueue(refreshError, null)
      authService.clearAuth()

      if (window.location.pathname !== loginPath) {
        window.location.href = loginPath
      }

      return Promise.reject(refreshError)
    } finally {
      isRefreshing = false
    }
  }
)

export default api
