import api from './api'

// Jira issues of failed executions.
export const issueTrackerService = {
  getSetting: async () => api.get('/issuetracker/setting'),

  saveSetting: async (setting) => api.put('/issuetracker/setting', setting),

  // The moves an issue can make, to pick the one that closes issues.
  listTransitions: async (issue) => api.get('/issuetracker/transitions', { params: { issue } }),

  getIssues: async (failedOccurrenceIds) => api.post('/issuetracker/issues', failedOccurrenceIds),

  // Opens the issue now, or comments on the open issue of the same job. Waits for Jira.
  open: async (failedOccurrenceId) => api.post(`/issuetracker/issues/${failedOccurrenceId}`),
}

// FailureIssueState of the API.
export const ISSUE_STATE = { opening: 0, open: 1, closing: 2, closed: 3, failed: 4 }
