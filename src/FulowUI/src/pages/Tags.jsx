import { useState, useEffect, useCallback } from 'react'
import { useNavigate } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import Icon from '../components/Icon'
import api from '../services/api'
import { getApiErrorMessage } from '../utils/errorUtils'
import { t as translate } from '../i18n'
import './Tags.css'
import { SkeletonGrid } from '../components/Skeleton'
import { ListHeader } from '../components/ListPage'

function Tags() {
  const { t } = useTranslation('tags')
  const [tags, setTags] = useState([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const navigate = useNavigate()

  const loadTags = useCallback(async () => {
    try {
      setLoading(true)
      setError(null)
      const response = await api.get('/jobs/tags')
      const tagList = response?.data?.data || response?.data || []
      setTags(tagList)
    } catch (err) {
      setError(getApiErrorMessage(err, translate('tags:errors.load')))
      console.error(err)
    } finally {
      setLoading(false)
    }
  }, [])

  useEffect(() => {
    loadTags()
  }, [loadTags])

  const handleTagClick = (tag) => {
    navigate('/jobs', {
      state: {
        filterByTag: tag
      }
    })
  }

  const header = (
    <ListHeader
      icon="label"
      title={t('title')}
      meta={<>
        {!loading && !error && <span>{t('total', { count: tags.length })}</span>}
        <span>{t('subtitle')}</span>
      </>}
    />
  )

  if (loading) {
    return (
      <div className="page tags-page">
        {header}
        <SkeletonGrid cards={8} lines={2} />
      </div>
    )
  }
  if (error) return <div className="page tags-page">{header}<div className="error">{error}</div></div>

  return (
    <div className="page tags-page">
      {header}

      {tags.length === 0 ? (
        <div className="empty-state">
          <p>{t('empty')}</p>
        </div>
      ) : (
        <div className="tags-grid">
          {tags.map((tag, index) => (
            <button
              key={index}
              className="tag-card"
              data-tour="tags.open"
              onClick={() => handleTagClick(tag)}
            >
              <Icon name="label" size={24} className="tag-icon" />
              <span className="tag-name">{tag}</span>
            </button>
          ))}
        </div>
      )}
    </div>
  )
}

export default Tags
