/** Number and cost formatting shared by the AI usage report and the AI budgets. */

export const formatNumber = (value) => (value ?? 0).toLocaleString()

// Unknown is not zero, so it is never shown as a number.
export const formatCost = (cost) => (cost === null || cost === undefined ? 'Unknown' : Number(cost).toLocaleString(undefined, { maximumFractionDigits: 6 }))
