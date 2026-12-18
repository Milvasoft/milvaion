import { siAirtable, siDiscord, siFirebase, siGithub, siGitlab, siGmail, siGooglecalendar, siGooglechat, siGoogledrive, siGooglesheets, siHubspot, siInstagram, siJira, siLinear, siNotion, siShopify, siStripe, siSupabase, siTelegram, siTodoist, siTrello, siWhatsapp, siYoutube } from 'simple-icons'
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
  supabase: siSupabase,
  firestore: siFirebase,
  hubspot: siHubspot,
  airtable: siAirtable,
  shopify: siShopify,
  linear: siLinear,
  trello: siTrello,
  gitlab: siGitlab,
  'google-drive': siGoogledrive,
  todoist: siTodoist,
  youtube: siYoutube,
}

// Our own products: their marks, drawn here. The ring follows the text colour so it shows in both themes.
const marks = {
  crewhall: {
    title: 'Crewhall',
    viewBox: '0 0 32 32',
    paths: [{ d: 'M26.17 28.13A14.219 14.219 0 0 1 21.514 29.948A2.718 2.718 0 0 1 20.457 24.615A8.783 8.783 0 0 0 23.333 23.492A2.718 2.718 0 0 1 26.17 28.13ZM12.919 28.969A14.219 14.219 0 0 1 8.791 26.149A2.718 2.718 0 0 1 12.598 22.269A8.783 8.783 0 0 0 15.148 24.01A2.718 2.718 0 0 1 12.919 28.969ZM4.751 18.499A14.219 14.219 0 0 1 4.751 13.501A2.718 2.718 0 0 1 10.104 14.456A8.783 8.783 0 0 0 10.104 17.544A2.718 2.718 0 0 1 4.751 18.499ZM8.791 5.851A14.219 14.219 0 0 1 12.919 3.031A2.718 2.718 0 0 1 15.148 7.99A8.783 8.783 0 0 0 12.598 9.731A2.718 2.718 0 0 1 8.791 5.851ZM21.514 2.052A14.219 14.219 0 0 1 26.17 3.87A2.718 2.718 0 0 1 23.333 8.508A8.783 8.783 0 0 0 20.457 7.385A2.718 2.718 0 0 1 21.514 2.052Z' }, { d: 'M14.149 16a4.6 4.6 0 1 0 9.201 0a4.6 4.6 0 1 0 -9.201 0Z', fill: '#118478' }],
  },
}

const symbols = {
  slack: 'tag',
  teams: 'groups',
  outlook: 'mail',
  onedrive: 'cloud',
  'azure-devops': 'account_tree',
  email: 'mail',
  webhook: 'webhook',
}

/** Whether a service key has a logo or a symbol to show. */
export const hasServiceLogo = (service) => Boolean(service && (brands[service] || marks[service] || symbols[service]))

/** The logo of a service a step talks to: a brand mark in its colour, or a symbol. */
export default function ServiceLogo({ service, size = 20 }) {
  const mark = marks[service]

  if (mark)
    return (
      <svg role="img" viewBox={mark.viewBox} width={size} height={size} fill="currentColor" aria-label={mark.title}>
        {mark.paths.map((path) => <path key={path.d} d={path.d} fill={path.fill} />)}
      </svg>
    )

  const brand = brands[service]

  if (!brand)
    return symbols[service] ? <Icon name={symbols[service]} size={size} /> : null

  return (
    <svg role="img" viewBox="0 0 24 24" width={size} height={size} fill={`#${brand.hex}`} aria-label={brand.title}>
      <path d={brand.path} />
    </svg>
  )
}
