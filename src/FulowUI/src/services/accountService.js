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
  }
}

export default accountService
