import api from './api'

// AI usage and budgets of the current project.
export const aiUsageService = {
  getSummary: async (params = {}) => {
    return api.get('/aiusage/summary', { params })
  },

  getBudgets: async () => {
    return api.get('/aibudgets')
  },

  createBudget: async (budget) => {
    return api.post('/aibudgets/budget', budget)
  },

  updateBudget: async (id, budget) => {
    return api.put('/aibudgets/budget', { id, ...budget })
  },

  deleteBudget: async (budgetId) => {
    return api.delete('/aibudgets/budget', { params: { budgetId } })
  }
}

export default aiUsageService
