import { t } from '../../i18n'

/** The messages of a refused response, joined. */
export function messageOf(response, fallback) {
  return response?.messages?.map(m => m.message).filter(Boolean).join(' ') || fallback || t('projects:errors.refused')
}

/** The list in a response, whether it is paged or not. */
export function listOf(response) {
  const data = response?.data ?? response
  if (Array.isArray(data)) return data
  if (Array.isArray(data?.data)) return data.data
  return []
}

export const PROJECT_COLORS = ['#3d45aa', '#0f766e', '#b45309', '#be123c', '#7c3aed', '#0369a1', '#4d7c0f', '#475569']

/** A slug from a name: lowercase letters, digits and dashes, as the server suggests it. */
export function slugFromName(name) {
  return (name || '').toLowerCase().replace(/ı/g, 'i').normalize('NFKD').replace(/[̀-ͯ]/g, '')
    .replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').replace(/-{2,}/g, '-').slice(0, 40).replace(/-+$/, '')
}

export const SLUG_PATTERN = /^[a-z0-9][a-z0-9-]{0,38}[a-z0-9]$/
