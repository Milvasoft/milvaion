// Measures how many jobs a second Fulow runs with several API and worker instances. See README.md.
import { execFileSync } from 'node:child_process'
import { randomBytes } from 'node:crypto'
import { fileURLToPath } from 'node:url'

const JOBS = Number(process.env.JOBS || 5000)
const RUNS = Number(process.env.RUNS || 2)
const SHAPES = (process.env.SHAPES || '1x1,2x1,1x2,2x2,3x3').split(',').map(s => s.split('x').map(Number))
const PORT = Number(process.env.LOAD_PORT || 5066)
const MAX_APIS = 4
// Docker gives each API a port of the range, in no fixed order: asked for after the start.
let API
const file = path => fileURLToPath(new URL(path, import.meta.url))
const FILES = ['-f', file('../../deploy/compose/all-in-one.yml'), '-f', file('./compose.override.yml')]
const SERVICES = ['postgres', 'redis', 'rabbitmq', 'seaweedfs', 'target', 'api', 'http-worker']

const docker = (...args) => execFileSync('docker', args, {
  encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'], maxBuffer: 64 * 1024 * 1024,
  env: { ...process.env, FULOW_PORT: `${PORT}-${PORT + MAX_APIS - 1}` },
})
const compose = (...args) => docker('compose', '-p', 'fulow-load', ...FILES, ...args)
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms))
const sql = text => compose('exec', '-T', 'postgres', 'psql', '-U', 'postgres', '-d', 'FulowDb', '-At', '-F', '|', '-c', text).trim()

async function until(what, check, seconds = 180) {
  for (const end = Date.now() + seconds * 1000; Date.now() < end; await sleep(500)) {
    const value = await Promise.resolve().then(check).catch(() => null)
    if (value) return value
  }
  throw new Error(`Timed out: ${what}`)
}

async function call(method, path, body, token) {
  const response = await fetch(API + path, {
    method,
    headers: { 'Content-Type': 'application/json', ...(token ? { Authorization: `Bearer ${token}` } : {}) },
    body: body && JSON.stringify(body),
  })
  const text = await response.text()
  const result = response.ok ? JSON.parse(text) : null
  if (!result?.isSuccess) throw new Error(`${method} ${path}: ${response.status} ${text.slice(0, 300)}`)
  return result.data
}

/** A new, empty stack for every run: rows of an earlier one would slow the next down. */
async function start(apis, workers) {
  compose('down', '-v', '--remove-orphans')
  compose('up', '-d', ...SERVICES)
  API = `http://${compose('port', 'api', '5000').trim()}/api/v1`
  await until('the API starts', () => fetch(`${API}/setup/status`).then(r => r.ok))

  const password = `Load-${randomBytes(12).toString('hex')}`
  const setup = compose('logs', '--no-color', 'api').match(/Fulow setup token: (\S+)/)[1]
  await call('POST', '/setup/complete', { token: setup, password })
  const { token } = await call('POST', '/account/login', { userName: 'rootuser', password, deviceId: 'load-test' })

  compose('up', '-d', '--no-recreate', '--scale', `api=${apis}`, '--scale', `http-worker=${workers}`, ...SERVICES)
  await until('every API is healthy', () => compose('ps', '--format', '{{.Health}}', 'api').trim().split('\n').filter(h => h === 'healthy').length === apis)
  await until('the worker registers', async () => (await call('PATCH', '/workers', {}, token.accessToken)).some(w => w.workerId === 'http-worker-01'))
  await sleep(10_000)

  return token.accessToken
}

async function measure(apis, workers) {
  const token = await start(apis, workers)
  const due = new Date(Date.now() + JOBS * 12 + 20_000)
  let next = 0

  await Promise.all(Array.from({ length: 16 }, async () => {
    while (next < JOBS) {
      const number = next++
      await call('POST', '/jobs/job', {
        displayName: `load ${number}`, workerId: 'http-worker-01', selectedJobName: 'HttpRequestSenderJob', executeAt: due.toISOString(),
        jobData: JSON.stringify({ url: 'http://target/', method: 'GET' }),
      }, token)
    }
  }))

  if (Date.now() > due - 5000) throw new Error('Creating the jobs took longer than planned. Lower JOBS.')

  await until('all jobs end', () => sql('SELECT count(*) FROM "JobOccurrences" WHERE "EndTime" IS NOT NULL') === String(JOBS), due / 1000 - Date.now() / 1000 + 300)

  const [dispatched, done, seconds, p50, p95, completed, jobs] = sql(`
    SELECT round(extract(epoch FROM max("CreatedAt") - '${due.toISOString()}')::numeric, 1), round(extract(epoch FROM max("EndTime") - '${due.toISOString()}')::numeric, 1),
           extract(epoch FROM max("EndTime") - min("StartTime")),
           round(percentile_cont(0.5) WITHIN GROUP (ORDER BY extract(epoch FROM "StartTime" - '${due.toISOString()}'))::numeric, 1),
           round(percentile_cont(0.95) WITHIN GROUP (ORDER BY extract(epoch FROM "StartTime" - '${due.toISOString()}'))::numeric, 1),
           count(*) FILTER (WHERE "Status" = 2), count(DISTINCT "JobId")
    FROM "JobOccurrences"`).split('|').map(Number)

  if (completed !== JOBS || jobs !== JOBS) throw new Error(`${completed} of ${JOBS} completed, ${jobs} different jobs`)

  return `| ${apis} | ${workers} | ${Math.round(JOBS / seconds)} jobs/s | ${dispatched} s | ${done} s | ${p50} s / ${p95} s |`
}

try {
  console.log('| API | Workers | Throughput | All dispatched after | All done after | Wait until the start, p50 / p95 |\n|---|---|---|---|---|---|')
  for (const [apis, workers] of SHAPES) for (let run = 0; run < RUNS; run++) console.log(await measure(apis, workers))
} finally {
  if (!process.env.KEEP) compose('down', '-v', '--remove-orphans')
}
