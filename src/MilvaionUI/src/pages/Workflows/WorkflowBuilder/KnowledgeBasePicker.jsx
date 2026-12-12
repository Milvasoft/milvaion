import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import Select from '../../../components/Select'
import knowledgeBaseService from '../../../services/knowledgeBaseService'

// Asked once per page. Without the permission to list bases the name is typed.
let basesRequest = null

const loadBaseNames = () => (basesRequest ??= knowledgeBaseService.getAll()
  .then(r => (r?.data?.data || r?.data || []).map(b => b.name).filter(Boolean).sort((a, b) => a.localeCompare(b)))
  .catch(() => []))

const OTHER = '__other__'

/**
 * The knowledge base of a node or an agent tool, by name: one of the project's bases, or a name
 * typed when there is no list or the base is made later.
 */
function KnowledgeBasePicker({ value, onChange, id }) {
  const { t } = useTranslation('knowledge')
  const [names, setNames] = useState([])
  const [another, setAnother] = useState(false)

  useEffect(() => {
    let active = true

    loadBaseNames().then(list => active && setNames(list))

    return () => { active = false }
  }, [])

  const listed = names.includes(value ?? '')
  const typing = another || (!!value && !listed)

  if (names.length === 0) {
    return <input id={id} className="wfb-input" value={value ?? ''} onChange={e => onChange(e.target.value)} placeholder={t('picker.placeholder')} aria-label={t('picker.label')} />
  }

  return (
    <>
      <Select
        id={id}
        className="wfb-select"
        value={typing ? OTHER : value ?? ''}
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
        {names.map(name => <option key={name} value={name}>{name}</option>)}
        <option value={OTHER}>{t('picker.another')}</option>
      </Select>
      {typing && <input className="wfb-input" value={value ?? ''} onChange={e => onChange(e.target.value)} placeholder={t('picker.placeholder')} aria-label={t('picker.label')} />}
      {typing && value && !listed && <span className="wfb-hint">{t('picker.notFound', { name: value })}</span>}
    </>
  )
}

export default KnowledgeBasePicker
