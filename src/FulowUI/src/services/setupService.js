import api from './api'

// The first-run setup. Anonymous; closed as soon as there is an administrator.
const setupService = {
  /** Whether the setup is open. */
  async isRequired() {
    const res = await api.get('/setup/status')
    return res?.data === true
  },

  async complete({ token, password, title, subtitle }) {
    return api.post('/setup/complete', { token, password, title: title || null, subtitle: subtitle || null })
  },
}

export default setupService
