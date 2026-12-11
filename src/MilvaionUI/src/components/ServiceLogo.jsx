import { siDiscord, siGithub, siGmail, siGooglecalendar, siGooglechat, siGooglesheets, siInstagram, siJira, siNotion, siStripe, siTelegram, siWhatsapp } from 'simple-icons'
import Icon from './Icon'

// Brand marks come from simple-icons (CC0). Brands that asked simple-icons to drop their logo (Slack, Microsoft)
// get a plain symbol instead.
const brands = {
  gmail: siGmail,
  whatsapp: siWhatsapp,
  telegram: siTelegram,
  github: siGithub,
  jira: siJira,
  'google-sheets': siGooglesheets,
  'google-chat': siGooglechat,
  'google-calendar': siGooglecalendar,
  instagram: siInstagram,
  discord: siDiscord,
  notion: siNotion,
  stripe: siStripe,
}

const symbols = {
  slack: 'tag',
  teams: 'groups',
  outlook: 'mail',
  email: 'mail',
  webhook: 'webhook',
}

/** Whether a service key has a logo or a symbol to show. */
export const hasServiceLogo = (service) => Boolean(service && (brands[service] || symbols[service]))

/** The logo of a service a step talks to: a brand mark in its colour, or a symbol. */
export default function ServiceLogo({ service, size = 20 }) {
  const brand = brands[service]

  if (!brand)
    return symbols[service] ? <Icon name={symbols[service]} size={size} /> : null

  return (
    <svg role="img" viewBox="0 0 24 24" width={size} height={size} fill={`#${brand.hex}`} aria-label={brand.title}>
      <path d={brand.path} />
    </svg>
  )
}
