import { useEffect, useMemo, useState } from 'react'
import { Link, useLocation, useParams } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'
import { publicAppClient } from '../../services/publicAppService'
import { isEmbed, pageErrorMessage } from '../PublicPages/publicPage'
import AppView from './AppView'
import useDataChanged from '../../hooks/useDataChanged'
import '../PublicPages/PublicPages.css'
import './AppView.css'

/**
 * A published app (/a/{token}). A public app opens for anyone with the address; the others ask the visitor to sign
 * in first. With ?embed=1 it fills the frame of another site without the outer chrome.
 */
export default function PublicApp() {
  const { token } = useParams()
  const { search } = useLocation()
  const embed = isEmbed(search)
  const { t } = useTranslation('apps')
  const client = useMemo(() => publicAppClient(token), [token])
  const [state, setState] = useState({ page: null, error: '', signIn: false, loading: true })

  useEffect(() => {
    const controller = new AbortController()

    client.describe(controller.signal).then(({ ok, status, data }) => {
      if (!ok || !data) return setState({ page: null, error: pageErrorMessage(status, data), signIn: !!data?.signIn, loading: false })

      setState({ page: data, error: '', signIn: false, loading: false })
    }).catch(error => {
      if (error?.name !== 'AbortError') setState({ page: null, error: pageErrorMessage(0), signIn: false, loading: false })
    })

    return () => controller.abort()
  }, [client])

  // The assistant changed an app in this browser: an open page follows, without its loading state.
  useDataChanged(() => client.describe().then(({ ok, data }) => {
    if (ok && data) setState(prev => (JSON.stringify(prev.page) === JSON.stringify(data) ? prev : { page: data, error: '', signIn: false, loading: false }))
  }).catch(() => { /* what is shown stays */ }))

  useEffect(() => {
    if (state.page?.name) document.title = state.page.name
  }, [state.page])

  const { page, error, signIn, loading } = state

  // The author chose the whole window: no name above, no frames, the components reach the edges.
  const fullPage = !!page?.definition?.fullPage

  return (
    <div className={'pp-page av-page' + (embed ? ' pp-page--embed' : '') + (fullPage ? ' av-page--full' : '')}>
      <main className="av-shell">
        {loading && <p className="pp-muted">{t('common:state.loading')}</p>}

        {!loading && error && (
          <div className="pp-card pp-unavailable" role="alert">
            <Icon name={signIn ? 'lock' : 'link_off'} size={36} />
            <p>{signIn ? t('view.signIn') : error}</p>
            {signIn && <Link className="pp-button" to="/login" state={{ from: `/a/${token}${search}` }}>{t('view.signInAction')}</Link>}
          </div>
        )}

        {!loading && page && (
          <>
            {!embed && !fullPage && (
              <header className="av-page-header">
                <h1>{page.name}</h1>
                {page.description && <p className="pp-description">{page.description}</p>}
              </header>
            )}
            <AppView page={page} client={client} />
          </>
        )}
      </main>
    </div>
  )
}
