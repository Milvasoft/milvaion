import api from './api'

export const accountService = {
  getDetail: async (userId) => {
    return api.get('/account/detail', { params: { userId } })
  },

  /** Saves the panel language (an API culture such as "tr-TR") in the user's profile. */
  updateLanguage: async (language) => {
    return api.put('/account/language', { language })
  },

  changePassword: async (userName, oldPassword, newPassword) => {
    return api.put('/account/password/change', {
      userName,
      oldPassword,
      newPassword
    })
  },

  getTwoFactor: async () => api.get('/account/two-factor'),

  /** Makes a secret for an authenticator app; nothing changes until enableTwoFactor gets a code of it. */
  setupTwoFactor: async (password) => api.post('/account/two-factor/setup', { password }),

  enableTwoFactor: async (code) => api.post('/account/two-factor/enable', { code }),

  renewRecoveryCodes: async (password, code) => api.post('/account/two-factor/recovery-codes', { password, code }),

  disableTwoFactor: async (password, code) => api.post('/account/two-factor/disable', { password, code })
}

export default accountService
