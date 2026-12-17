import api from './api'

// SIEM forwarders of the audit log. The credential header value goes in and never comes back out;
// an empty one keeps the stored value while the destination stays the same.
export const auditForwarderService = {
  getAll: async () => api.get('/auditforwarders'),

  create: async (forwarder) => api.post('/auditforwarders/forwarder', forwarder),

  update: async (id, forwarder) => api.put('/auditforwarders/forwarder', { id, ...forwarder }),

  delete: async (forwarderId) => api.delete('/auditforwarders/forwarder', { params: { forwarderId } }),

  // Sends one test event: through the saved forwarder, or with the settings in the form.
  test: async ({ forwarderId, type, settings }) => api.post('/auditforwarders/forwarder/test', { forwarderId, type, settings }),
}

export default auditForwarderService
