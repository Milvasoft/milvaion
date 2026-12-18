import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import Select from '../../../components/Select'
import knowledgeBaseService from '../../../services/knowledgeBaseService'
import { findKnowledgeBase } from './knowledgeNode'

// Asked once per page. Without the permission to list bases the name is typed.
let basesRequest = null

const loadBases = () => (basesRequest ??= knowledgeBaseService.getAll()
  .then(r => (r?.data?.data || r?.data || [])
    .filter(b => b?.name)
    .map(b => ({ id: b.id, name: b.name }))
    .sort((a, b) => a.name.localeCompare(b.name)))
  .catch(() => []))

const OTHER = '__other__'

/**
 * The knowledge base of a node or an agent tool, by name: one of the project's bases, or a name
 * typed when there is no list or the base is made later. A base saved by its id, as the API
 * accepts, is shown as that base. `tour` names it for guided tours.
 */
function KnowledgeBasePicker({ value, onChange, id, tour }) {
  const { t } = useTranslation('knowledge')
  const [bases, setBases] = useState([])
  const [another, setAnother] = useState(false)

  useEffect(() => {
    let active = true

    loadBases().then(list => active && setBases(list))

    return () => { active = false }
  }, [])

  const found = findKnowledgeBase(bases, value)
  const typing = another || (!!value && !found)

  if (bases.length === 0) {
    return <input data-tour={tour} data-field-drop="off" id={id} className="wfb-input" value={value ?? ''} onChange={e => onChange(e.target.value)} placeholder={t('picker.placeholder')} aria-label={t('picker.label')} />
  }

  return (
    <>
      <Select
        data-tour={tour}
        id={id}
        className="wfb-select"
        value={typing ? OTHER : found?.name ?? ''}
        onChange={e => {
          if (e.target.value === OTHER) {
            setAnother(true)
            return
          }

          setAnother(false)
          onChange(e.target.value)
        }}
        aria-label={t('picker.label')}
      >
        <option value="">{t('picker.select')}</option>
        {bases.map(base => <option key={base.id ?? base.name} value={base.name}>{base.name}</option>)}
        <option value={OTHER}>{t('picker.another')}</option>
      </Select>
      {typing && <input data-tour="knowledge-base.typed-name" data-field-drop="off" className="wfb-input" value={value ?? ''} onChange={e => onChange(e.target.value)} placeholder={t('picker.placeholder')} aria-label={t('picker.label')} />}
      {typing && value && !found && !value.includes('{{') && <span className="wfb-hint">{t('picker.notFound', { name: value })}</span>}
    </>
  )
}

export default KnowledgeBasePicker
