import api from './api'

// Identity providers (SSO). Secrets go in on create/update and never come back out; an empty one keeps the stored value.
export const identityProviderService = {
  getAll: async () => api.get('/identityproviders'),

  create: async (provider) => api.post('/identityproviders/provider', provider),

  update: async (id, provider) => api.put('/identityproviders/provider', { id, ...provider }),

  delete: async (providerId) => api.delete('/identityproviders/provider', { params: { providerId } }),

  // Tests the saved settings.
  test: async (providerId) => api.post('/identityproviders/provider/test', { providerId }),
}

export default identityProviderService
