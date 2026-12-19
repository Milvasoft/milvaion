import { useState, useEffect, useCallback } from 'react'
import { useTranslation } from 'react-i18next'
import knowledgeBaseService from '../../services/knowledgeBaseService'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import Modal from '../../components/Modal'
import FileField from '../../components/JobDataForm/FileField'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { parseFileRef } from '../../utils/fileRefs'
import { formatNumber } from '../../i18n/format'
import TableActions, { ActionButton } from '../../components/TableActions'
import { StatusCell, TableEmpty, TimeCell } from '../../components/TableParts'
import {
  ACCEPT, DEFAULT_TOP_K, DOCUMENT_STATUS_STYLE, MAX_FILE_MB, MAX_TOP_K, POLL_INTERVAL_MS,
  documentNameFromFile, documentStatusKey, isProcessing, needsPolling, scoreText,
} from './knowledgeBases'
import '../../components/JobDataForm/JobDataForm.css'

const SOURCE_ICONS = { text: 'notes', file: 'description', workflow: 'account_tree' }

const emptyDocument = () => ({ mode: 'file', name: '', text: '', fileRef: '', replace: true })

/** One line of where a document came from and how big it is. */
function DocumentMeta({ document }) {
  const { t } = useTranslation('knowledge')
  const parsed = parseFileRef(document.fileRef)
  const parts = [
    t(`detail.sources.${document.source}`, { defaultValue: document.source }),
    parsed?.name,
    document.characterCount != null ? t('detail.characters', { count: document.characterCount, formatted: formatNumber(document.characterCount) }) : null,
  ].filter(Boolean)

  return <span className="mv-table-muted">{parts.join(' · ')}</span>
}

/**
 * The documents of one knowledge base, adding and deleting them, and a search to try what the
 * base returns. The list is asked again every few seconds while a document is being processed.
 */
function KnowledgeBaseDetail({ base, canUpdate, onBack, onEdit, onChanged }) {
  const { t } = useTranslation('knowledge')
  const [documents, setDocuments] = useState([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)

  const [showAdd, setShowAdd] = useState(false)
  const [draft, setDraft] = useState(emptyDocument())
  const [adding, setAdding] = useState(false)
  const [addError, setAddError] = useState('')

  const [query, setQuery] = useState('')
  const [topK, setTopK] = useState(String(DEFAULT_TOP_K))
  const [searching, setSearching] = useState(false)
  const [results, setResults] = useState(null)
  const [searchError, setSearchError] = useState('')

  const { modalProps, showConfirm, showSuccess, showError } = useModal()

  const load = useCallback(async () => {
    try {
      const response = await knowledgeBaseService.getDocuments(base.id)
      setDocuments(response?.data?.data || response?.data || [])
      setError(null)
    } catch (err) {
      setError(getApiErrorMessage(err, t('errors.loadDocuments')))
    } finally {
      setLoading(false)
    }
  }, [base.id, t])

  useEffect(() => {
    load()
  }, [load])

  // Processing runs on the server; the list follows it until every document is ready or failed.
  const polling = needsPolling(documents)

  useEffect(() => {
    if (!polling) return undefined

    const timer = setInterval(load, POLL_INTERVAL_MS)

    return () => clearInterval(timer)
  }, [polling, load])

  // The counts on the list page follow once processing ends.
  useEffect(() => {
    if (!polling && !loading) onChanged?.()
  }, [polling, loading, onChanged])

  const setField = (field, value) => setDraft(prev => ({ ...prev, [field]: value }))

  const openAdd = () => {
    setDraft(emptyDocument())
    setAddError('')
    setShowAdd(true)
  }

  const chooseFile = (ref) => setDraft(prev => {
    const fileName = documentNameFromFile(parseFileRef(ref)?.name)

    // The name follows the file until it is typed.
    const followsFile = !prev.name || prev.name === documentNameFromFile(parseFileRef(prev.fileRef)?.name)

    return { ...prev, fileRef: ref ?? '', name: followsFile ? fileName : prev.name }
  })

  const handleAdd = async () => {
    const name = draft.name.trim()

    if (!name) return setAddError(t('validation.documentName'))
    if (draft.mode === 'text' && !draft.text.trim()) return setAddError(t('validation.text'))
    if (draft.mode === 'file' && !draft.fileRef) return setAddError(t('validation.file'))

    setAdding(true)
    setAddError('')

    try {
      const response = await knowledgeBaseService.addDocument({
        knowledgeBaseId: base.id,
        name,
        ...(draft.mode === 'text' ? { text: draft.text } : { fileRef: draft.fileRef }),
        replace: draft.replace,
      })

      if (response?.isSuccess === false) {
        setAddError(response.messages?.map(m => m.message).join(' ') || t('errors.addDocument'))
        return
      }

      reportToTour('document added')
      setShowAdd(false)
      await load()
    } catch (err) {
      setAddError(getApiErrorMessage(err, t('errors.addDocument')))
    } finally {
      setAdding(false)
    }
  }

  const handleDelete = async (document) => {
    const confirmed = await showConfirm(
      t('detail.deleteDocument.message', { name: document.name }),
      t('detail.deleteDocument.title'),
      t('common:actions.delete'),
      t('common:actions.cancel')
    )
    if (!confirmed) return

    try {
      const response = await knowledgeBaseService.deleteDocument(document.id)
      if (response?.isSuccess === false) {
        await showError(response.messages?.[0]?.message || t('errors.deleteDocument'))
        return
      }
      reportToTour('document deleted')
      await load()
      onChanged?.()
      await showSuccess(t('toast.documentDeleted'))
    } catch (err) {
      await showError(getApiErrorMessage(err, t('errors.deleteDocument')))
    }
  }

  const handleSearch = async (event) => {
    event?.preventDefault()

    const k = Number(topK)

    if (!query.trim()) return setSearchError(t('validation.query'))
    if (!Number.isInteger(k) || k < 1 || k > MAX_TOP_K) return setSearchError(t('validation.topK', { max: MAX_TOP_K }))

    setSearching(true)
    setSearchError('')

    try {
      const response = await knowledgeBaseService.search({ knowledgeBaseId: base.id, query: query.trim(), topK: k, minScore: 0 })

      if (response?.isSuccess === false) {
        setSearchError(response.messages?.map(m => m.message).join(' ') || t('errors.search'))
        setResults(null)
        return
      }

      setResults(response?.data || [])
    } catch (err) {
      setSearchError(getApiErrorMessage(err, t('errors.search')))
      setResults(null)
    } finally {
      setSearching(false)
    }
  }

  const readyCount = documents.filter(d => documentStatusKey(d.status) === 'ready').length

  return (
    <>
      <Modal {...modalProps} />

      <div className="knowledge-detail-head">
        <button type="button" className="btn btn-secondary btn-sm" onClick={onBack}>
          <Icon name="arrow_back" size={16} />{t('detail.back')}
        </button>
        <div className="knowledge-detail-title">
          <h3><Icon name="menu_book" size={20} />{base.name}</h3>
          <span className="mv-table-muted">
            {[base.connectionName, base.embeddingModel, base.dimensions ? t('dimensionsShort', { count: base.dimensions }) : null,
              t('detail.chunking', { size: formatNumber(base.chunkSize), overlap: formatNumber(base.chunkOverlap) })].filter(Boolean).join(' · ')}
          </span>
          {base.description && <span className="mv-table-muted">{base.description}</span>}
        </div>
        <div className="knowledge-detail-actions">
          {onEdit && (
            <button type="button" className="btn btn-secondary btn-sm" data-tour="kb.edit" onClick={onEdit}>
              <Icon name="edit" size={16} />{t('common:actions.edit')}
            </button>
          )}
          {canUpdate && (
            <button type="button" className="create-btn" data-tour="kb.upload" onClick={openAdd}>
              <Icon name="add" size={18} />
              <span>{t('detail.addDocument')}</span>
            </button>
          )}
        </div>
      </div>

      {loading ? <SkeletonTable rows={4} columns={4} /> : (
        <div className="mv-table-card">
          <div className="mv-table-scroll">
            <table className="mv-table">
              <thead>
                <tr>
                  <th>{t('detail.columns.document')}</th>
                  <th>{t('detail.columns.status')}</th>
                  <th>{t('detail.columns.chunks')}</th>
                  <th>{t('detail.columns.updated')}</th>
                  {canUpdate && <th className="mv-table-actions">{t('common:fields.actions')}</th>}
                </tr>
              </thead>
              <tbody>
                {documents.length === 0 && <TableEmpty colSpan={canUpdate ? 5 : 4} icon={error ? 'error' : 'description'} message={error || t('detail.empty')} />}
                {documents.map(document => {
                  const key = documentStatusKey(document.status)
                  const style = DOCUMENT_STATUS_STYLE[key]

                  return (
                    <tr key={document.id} className="mv-table-row">
                      <td>
                        <span className="mv-table-primary">
                          <Icon name={SOURCE_ICONS[document.source] ?? 'description'} size={15} /> {document.name}
                        </span>
                        <DocumentMeta document={document} />
                      </td>
                      <td>
                        <StatusCell status={{ ...style, label: t(`detail.status.${key}`) }} spinning={isProcessing(document)} />
                        {key === 'failed' && document.error && <span className="mv-table-muted knowledge-error">{document.error}</span>}
                      </td>
                      <td>{key === 'ready' ? formatNumber(document.chunkCount ?? 0) : '—'}</td>
                      <td><TimeCell value={document.updatedAt || document.creationDate} /></td>
                      {canUpdate && (
                        <td className="mv-table-actions">
                          <TableActions>
                            <ActionButton intent="danger" icon="delete" title={t('common:actions.delete')} onClick={() => handleDelete(document)} />
                          </TableActions>
                        </td>
                      )}
                    </tr>
                  )
                })}
              </tbody>
            </table>
          </div>
        </div>
      )}

      <section className="knowledge-search">
        <h4><Icon name="search" size={18} />{t('detail.search.title')}</h4>
        <form className="knowledge-search-form" data-tour-scope="kb.search-form" onSubmit={handleSearch}>
          <div className="form-group knowledge-search-query">
            <label htmlFor="kbQuery"><InfoTip text={t('detail.search.queryHint')} />{t('detail.search.query')}</label>
            <input id="kbQuery" type="text" className="form-input" value={query} onChange={(e) => setQuery(e.target.value)} placeholder={t('detail.search.queryPlaceholder')} />
          </div>
          <div className="form-group knowledge-search-topk">
            <label htmlFor="kbTopK"><InfoTip text={t('detail.search.topKHint')} />{t('detail.search.topK')}</label>
            <input id="kbTopK" type="number" min="1" max={MAX_TOP_K} className="form-input" value={topK} onChange={(e) => setTopK(e.target.value)} />
          </div>
          <button type="submit" className="btn-submit" data-tour="kb.search" disabled={searching || readyCount === 0}>
            {searching ? t('detail.search.searching') : t('detail.search.run')}
          </button>
        </form>

        {readyCount === 0 && !loading && <span className="mv-table-muted">{t('detail.search.nothingReady')}</span>}
        {searchError && <div className="form-error" role="alert"><Icon name="error" size={16} /><span>{searchError}</span></div>}

        {results && results.length === 0 && <span className="mv-table-muted">{t('detail.search.noResults')}</span>}
        {results && results.length > 0 && (
          <ol className="knowledge-results">
            {results.map(result => (
              <li key={`${result.documentId}-${result.chunkIndex}`}>
                <div className="knowledge-result-head">
                  <span className="knowledge-score" title={String(result.score)}>{scoreText(result.score)}</span>
                  <span className="mv-table-primary">{result.documentName}</span>
                  <span className="mv-table-muted">{t('detail.search.chunk', { index: result.chunkIndex + 1 })}</span>
                </div>
                <p>{result.text}</p>
              </li>
            ))}
          </ol>
        )}
      </section>

      {showAdd && (
        <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) setShowAdd(false) }}>
          <div className="form-modal knowledge-base-form-modal" role="dialog" aria-modal="true" aria-label={t('detail.add.title', { name: base.name })}>
            <div className="form-modal-header">
              <h2>{t('detail.add.title', { name: base.name })}</h2>
              <button className="modal-close-btn" onClick={() => setShowAdd(false)} aria-label={t('common:actions.close')}>
                <Icon name="close" size={20} />
              </button>
            </div>

            <div className="form-modal-body" data-tour-scope="kb.document-form">
              {addError && <div className="form-error" role="alert"><Icon name="error" size={16} /><span>{addError}</span></div>}

              <div className="form-group">
                <div className="jdf-view" role="tablist" aria-label={t('detail.add.source')}>
                  {[['file', 'upload_file'], ['text', 'notes']].map(([mode, icon]) => (
                    <button key={mode} type="button" role="tab" aria-selected={draft.mode === mode} className={draft.mode === mode ? 'is-on' : ''} onClick={() => setField('mode', mode)}>
                      <Icon name={icon} size={16} />{t(`detail.add.modes.${mode}`)}
                    </button>
                  ))}
                </div>
              </div>

              {draft.mode === 'file' && (
                <div className="form-group">
                  <label htmlFor="kbFile"><InfoTip text={t('detail.add.fileHint', { types: ACCEPT.replaceAll(',', ' '), size: MAX_FILE_MB })} />{t('detail.add.file')} *</label>
                  <FileField id="kbFile" value={draft.fileRef || undefined} onChange={chooseFile} hint={{ accept: ACCEPT, maxSizeMb: MAX_FILE_MB }} retentionDays={0} ariaLabel={t('detail.add.file')} />
                </div>
              )}

              <div className="form-group">
                <label htmlFor="kbDocName"><InfoTip text={t('detail.add.nameHint')} />{t('detail.add.name')} *</label>
                <input id="kbDocName" type="text" className="form-input" value={draft.name} onChange={(e) => setField('name', e.target.value)} placeholder={t('detail.add.namePlaceholder')} />
              </div>

              {draft.mode === 'text' && (
                <div className="form-group">
                  <label htmlFor="kbText">{t('detail.add.text')} *</label>
                  <textarea id="kbText" className="form-input" rows={10} value={draft.text} onChange={(e) => setField('text', e.target.value)} placeholder={t('detail.add.textPlaceholder')} />
                </div>
              )}

              <div className="form-group">
                <label className="knowledge-check mv-switch">
                  <input type="checkbox" checked={draft.replace} onChange={(e) => setField('replace', e.target.checked)} />
                  <InfoTip text={t('detail.add.replaceHint')} />
                  <span>{t('detail.add.replace')}</span>
                </label>
              </div>
            </div>

            <div className="form-modal-footer">
              <button className="btn-cancel" onClick={() => setShowAdd(false)}>{t('common:actions.cancel')}</button>
              <button className="btn-submit" data-tour="kb.document-save" onClick={handleAdd} disabled={adding}>
                {adding ? t('common:state.saving') : t('detail.add.submit')}
              </button>
            </div>
          </div>
        </div>
      )}
    </>
  )
}

export default KnowledgeBaseDetail
