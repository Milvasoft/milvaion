import { Link } from 'react-router-dom'
import PropTypes from 'prop-types'
import Icon from './Icon'
import { userCan } from '../utils/permissions'
import '../pages/Import/ImportPage.css'

/** Opens the import wizard, for those who may plan an import. */
function ImportButton({ title = 'Import from n8n, Kestra, crontab, Kubernetes, Hangfire, Quartz.NET or Temporal' }) {
  if (!userCan('ImportManagement.Plan')) return null

  return (
    <Link to="/import" className="import-entry-btn" title={title}>
      <Icon name="upload_file" size={18} />
      <span>Import</span>
    </Link>
  )
}

ImportButton.propTypes = { title: PropTypes.string }

export default ImportButton
