import { execFileSync } from 'node:child_process'
import { fileURLToPath } from 'node:url'

const PROJECT = 'fulow-e2e'
const PORT = process.env.E2E_PORT || '5077'
const FILE = fileURLToPath(new globalThis.URL('../../deploy/compose/standalone.yml', import.meta.url))

export const URL = `http://localhost:${PORT}`

const compose = (...args) => execFileSync('docker', ['compose', '--progress', 'quiet', '-p', PROJECT, '-f', FILE, ...args], {
  encoding: 'utf8',
  stdio: ['ignore', 'pipe', 'inherit'],
  env: { ...process.env, FULOW_PORT: PORT, FULOW_VERSION: process.env.FULOW_VERSION || 'e2e' },
})

/** A new, empty Fulow: what an earlier run left behind goes first. */
export async function start() {
  stop()
  compose('up', '-d')

  for (let i = 0; i < 120; i++) {
    const ready = await fetch(`${URL}/api/v1/setup/status`).then(r => r.ok, () => false)
    if (ready) return
    await new Promise(resolve => setTimeout(resolve, 1000))
  }

  console.error(compose('logs', '--tail', '100', 'api'))
  throw new Error('Fulow did not start.')
}

export const stop = () => compose('down', '-v', '--remove-orphans')

/** The token the first start prints into the log of the API. */
export const setupToken = () => compose('logs', '--no-color', 'api').match(/Fulow setup token: (\S+)/)[1]
