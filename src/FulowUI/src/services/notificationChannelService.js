import api from './api'

// Notification channels added in the panel. Secrets go in and never come back out; an empty one keeps the stored value.
export const notificationChannelService = {
  getAll: async () => api.get('/notificationchannels'),

  create: async (channel) => api.post('/notificationchannels/channel', channel),

  update: async (id, channel) => api.put('/notificationchannels/channel', { id, ...channel }),

  delete: async (channelId) => api.delete('/notificationchannels/channel', { params: { channelId } }),

  // Sends a test message through the saved channel.
  test: async (channelId) => api.post('/notificationchannels/channel/test', { channelId }),
}

export default notificationChannelService
