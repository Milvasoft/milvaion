import { useState } from 'react'
import PropTypes from 'prop-types'
import { useLocation, useParams } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'
import publicPageService from '../../services/publicPageService'
import { isEmbed, pageErrorMessage } from './publicPage'
import { LaidOutForm, ResultView } from './FormRenderer'
import usePublicPage from './usePublicPage'
import './PublicPages.css'

/** The form itself, once the page is known. */
function FormBody({ token, page }) {
  const { t } = useTranslation('publicPages')
  const [done, setDone] = useState(null)
  const [round, setRound] = useState(0)

  const upload = async (field, file) => {
    const { ok, status, data } = await publicPageService.uploadFile(token, field, file)

    if (!ok) return { error: pageErrorMessage(status, data) }

    return { ref: data.ref, name: data.name, size: data.size }
  }

  const submit = async (answers) => {
    const { ok, status, data } = await publicPageService.submitForm(token, answers)

    if (!ok) return { error: pageErrorMessage(status, data) }
    if (data?.ok === false) return { error: data.error || t('form.failed') }

    // Still running after the page gave up waiting: the answers were received.
    const pending = status === 202

    setDone({
      message: data?.message || page.successMessage || (page.waitForResult && !pending ? '' : t('form.thanks')),
      result: page.waitForResult && !pending ? data?.result : undefined,
      pending: page.waitForResult && pending,
    })
  }

  const again = () => {
    setDone(null)
    setRound(r => r + 1)
  }

  if (done) {
    return (
      <div className="pp-done" role="status">
        <Icon name={done.pending ? 'hourglass_top' : 'check_circle'} size={44} className="pp-done-icon" />
        {done.message && <p className="pp-done-text">{done.message}</p>}
        {done.pending && <p className="pp-muted">{t('form.stillRunning')}</p>}
        {done.result !== undefined && <div className="pp-result"><ResultView result={done.result} /></div>}
        <button type="button" className="pp-button pp-button--ghost" onClick={again}>{t('form.again')}</button>
      </div>
    )
  }

  return <LaidOutForm key={round} schema={page.schema} layout={page.layout} submitLabel={page.submitLabel} onSubmit={submit} upload={upload} />
}

FormBody.propTypes = { token: PropTypes.string.isRequired, page: PropTypes.object.isRequired }

/** A public form (/f/{token}): anyone with the address fills it in, and the answers start a run of the workflow. */
export default function PublicForm() {
  const { token } = useParams()
  const { search } = useLocation()
  const embed = isEmbed(search)
  const { t } = useTranslation('publicPages')
  const { page, error, loading } = usePublicPage(token, 'form')

  return (
    <div className={'pp-page' + (embed ? ' pp-page--embed' : '')}>
      <main className={'pp-card' + (page?.layout?.steps?.some(st => st?.sections?.some(sec => Number(sec?.columns) > 1)) ? ' pp-card--wide' : '')}>
        {loading && <p className="pp-muted">{t('common:state.loading')}</p>}
        {!loading && error && (
          <div className="pp-unavailable" role="alert">
            <Icon name="link_off" size={36} />
            <p>{error}</p>
          </div>
        )}
        {page && (
          <>
            {!embed && (
              <header className="pp-header">
                <h1>{page.title}</h1>
                {page.description && <p className="pp-description">{page.description}</p>}
              </header>
            )}
            <FormBody token={token} page={page} />
          </>
        )}
      </main>
    </div>
  )
}
