import { Link } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import Icon from './Icon'
import { userCan } from '../utils/permissions'
import '../pages/Import/ImportPage.css'

/** Opens the import wizard, for those who may plan an import. */
function ImportButton() {
  const { t } = useTranslation('import')

  if (!userCan('ImportManagement.Plan')) return null

  return (
    <Link to="/import" className="import-entry-btn" data-tour="import.open" title={t('button.title')}>
      <Icon name="upload_file" size={18} />
      <span>{t('button.label')}</span>
    </Link>
  )
}

export default ImportButton
