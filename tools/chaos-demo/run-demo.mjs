#!/usr/bin/env node
// Recorded failure demo: starts a Milvaion stack built from this checkout, injects failures (a worker killed mid-job,
// the API killed, PostgreSQL restarted), records the Milvaion dashboard and a status panel with headless Chrome, and
// renders a 1080p video with captions using ffmpeg.
//
//   node tools/chaos-demo/run-demo.mjs --out E:\project-medias\milvaion\cikti\2026-12-03_chaos-demo
//
// Needs Docker, Chrome and ffmpeg. Options: --skip-build (reuse the images), --keep (leave the stack running),
// --chrome <path>. The stack uses the compose project "milvaion-chaos-demo" and port 5610; nothing else is touched.

import { spawn, spawnSync } from 'node:child_process';
import { createServer } from 'node:http';
import { existsSync, mkdirSync, readFileSync, readdirSync, rmSync, writeFileSync, copyFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { tmpdir } from 'node:os';

const here = dirname(fileURLToPath(import.meta.url));
const repo = resolve(here, '..', '..');
const args = process.argv.slice(2);
const option = (name, fallback) => { const i = args.indexOf(name); return i >= 0 ? args[i + 1] : fallback; };
const flag = (name) => args.includes(name);

const outDir = resolve(option('--out', join(repo, 'chaos-demo-output')));
const framesDir = join(outDir, 'frames');
const ledgerDir = join(outDir, 'ledger');
const apiPort = Number(option('--api-port', '5610'));
const panelPort = Number(option('--panel-port', '5612'));
const debugPort = Number(option('--debug-port', '9339'));
const project = 'milvaion-chaos-demo';
const composeFile = join(here, 'docker-compose.yml');
const api = `http://127.0.0.1:${apiPort}`;
const password = `Demo-${Math.random().toString(36).slice(2)}!Aa1`;
const chromePath = option('--chrome', process.platform === 'win32'
  ? 'C:/Program Files/Google/Chrome/Application/chrome.exe'
  : '/usr/bin/google-chrome');

const UI = { width: 1280, height: 1080 };
const PANEL = { width: 640, height: 1080 };
const FPS_CAPTURE = 2;

// ---------------------------------------------------------------------------------------------------------------------
// Shell

const env = { ...process.env, CHAOS_LEDGER_HOST_DIR: ledgerDir, CHAOS_DEMO_API_PORT: String(apiPort) };

function run(cmd, cmdArgs, { quiet = false, allowFail = false } = {}) {
  const result = spawnSync(cmd, cmdArgs, { env, encoding: 'utf8', maxBuffer: 64 * 1024 * 1024 });
  if (!quiet && result.stdout) process.stdout.write(result.stdout);
  if (result.status !== 0 && !allowFail)
    throw new Error(`${cmd} ${cmdArgs.join(' ')} failed (${result.status}): ${result.stderr || result.stdout}`);
  return result;
}

const compose = (...a) => run('docker', ['compose', '-p', project, '-f', composeFile, ...a], { quiet: true });
const container = (service) => `${project}-${service}-1`;
const sleep = (ms) => new Promise(r => setTimeout(r, ms));

function sql(query) {
  const r = run('docker', ['exec', container('postgres'), 'psql', '-U', 'postgres', '-d', 'MilvaionDb', '-At', '-F', '|', '-c', query], { quiet: true, allowFail: true });
  if (r.status !== 0) throw new Error(r.stderr);
  return r.stdout.trim().split('\n').filter(Boolean).map(l => l.split('|'));
}

// ---------------------------------------------------------------------------------------------------------------------
// Milvaion API

let token = null;

async function call(method, path, body, auth = true) {
  const response = await fetch(`${api}/api/v1/${path}`, {
    method,
    headers: { 'Content-Type': 'application/json', ...(auth && token ? { Authorization: `Bearer ${token}` } : {}) },
    body: body ? JSON.stringify(body) : undefined,
  });
  const json = await response.json().catch(() => ({}));
  if (!response.ok || !json.isSuccess) throw new Error(`${method} ${path}: ${response.status} ${JSON.stringify(json).slice(0, 300)}`);
  return json.data;
}

async function waitFor(what, check, timeoutMs = 240000) {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    try { if (await check()) return; } catch { /* not yet */ }
    await sleep(500);
  }
  throw new Error(`Timed out waiting for ${what}`);
}

const live = async () => (await fetch(`${api}/api/v1/healthcheck/live`)).ok;

async function createJob(durationMs, executeAt, name) {
  return call('POST', 'jobs/job', {
    displayName: name,
    workerId: 'chaos-demo',
    selectedJobName: 'ChaosJob',
    jobData: JSON.stringify({ durationMs, tickMs: 500 }),
    executeAt: executeAt.toISOString(),
    isActive: true,
  });
}

// ---------------------------------------------------------------------------------------------------------------------
// Panel state, served to the panel page

const startedAt = Date.now();
const state = {
  clock: '',
  services: [],
  stats: {},
  terminal: [],
  summary: null,
};
const jobIds = [];
const timeline = { main: [], summary: [] };
const events = []; // { at (seconds into the recording), caption }
let recordingStart = null;

const say = (text, kind = 'l') => { state.terminal.push({ text, kind }); console.log(text); };
const caption = (text) => {
  const at = recordingStart ? (Date.now() - recordingStart) / 1000 : 0;
  events.push({ at, text });
  say(`# ${text}`, 'note');
};

function servicesUp() {
  const r = run('docker', ['ps', '--filter', `label=com.docker.compose.project=${project}`, '--format', '{{.Label "com.docker.compose.service"}}|{{.State}}'], { quiet: true, allowFail: true });
  const running = new Set((r.stdout || '').trim().split('\n').filter(l => l.endsWith('|running')).map(l => l.split('|')[0]));
  return [
    ['API', 'api'], ['PostgreSQL', 'postgres'], ['RabbitMQ', 'rabbitmq'], ['Redis', 'redis'], ['Worker A', 'worker-a'], ['Worker B', 'worker-b'],
  ].map(([name, service]) => ({ name, up: running.has(service) }));
}

function readLedger() {
  const entries = [];
  if (!existsSync(ledgerDir)) return entries;
  for (const file of readdirSync(ledgerDir).filter(f => f.startsWith('ledger-'))) {
    for (const line of readFileSync(join(ledgerDir, file), 'utf8').split('\n')) {
      const [kind, id, pid] = line.split('|');
      if (id && (kind === 'S' || kind === 'F')) entries.push({ kind, id, pid: `${file}:${pid}` });
    }
  }
  return entries;
}

function refreshState() {
  state.clock = `t + ${((Date.now() - (recordingStart ?? startedAt)) / 1000).toFixed(0)} s`;
  state.services = servicesUp();

  const ledger = readLedger();
  const finishes = new Map();
  for (const e of ledger.filter(e => e.kind === 'F')) finishes.set(e.id, (finishes.get(e.id) ?? 0) + 1);

  state.stats.starts = ledger.filter(e => e.kind === 'S').length;
  state.stats.finishes = ledger.filter(e => e.kind === 'F').length;
  state.stats.dups = [...finishes.values()].filter(n => n > 1).length;
  state.stats.jobs = jobIds.length;

  try {
    const counts = Object.fromEntries(sql(`SELECT "Status", count(*) FROM "JobOccurrences" GROUP BY 1`).map(([s, n]) => [Number(s), Number(n)]));
    state.stats.queued = counts[0] ?? 0;
    state.stats.running = counts[1] ?? 0;
    state.stats.completed = counts[2] ?? 0;
    state.stats.failed = (counts[3] ?? 0) + (counts[5] ?? 0) + (counts[6] ?? 0);
    state.stats.redelivered = Number(sql(`SELECT count(DISTINCT "OccurrenceId") FROM "JobOccurrenceLogs" WHERE "Category" = 'Redelivery'`)[0]?.[0] ?? 0);
  } catch { /* the database is down on purpose: keep the last numbers */ }
}

const panelHtml = readFileSync(join(here, 'panel.html'), 'utf8');
const server = createServer((req, res) => {
  if (req.url.startsWith('/state')) {
    res.writeHead(200, { 'Content-Type': 'application/json', 'Cache-Control': 'no-store' });
    res.end(JSON.stringify(state));
  } else {
    res.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8' });
    res.end(panelHtml);
  }
});

// ---------------------------------------------------------------------------------------------------------------------
// Chrome over the DevTools protocol

class Tab {
  constructor(ws) { this.ws = ws; this.id = 0; this.pending = new Map(); ws.onmessage = (m) => { const msg = JSON.parse(m.data); if (msg.id && this.pending.has(msg.id)) { this.pending.get(msg.id)(msg); this.pending.delete(msg.id); } }; }
  // Each page gets a window of its own: a background tab in the same window is throttled and its screenshots can hang.
  static async open(url, { width, height }) {
    const version = await (await fetch(`http://127.0.0.1:${debugPort}/json/version`)).json();
    const browser = new WebSocket(version.webSocketDebuggerUrl);
    await new Promise((ok, fail) => { browser.onopen = ok; browser.onerror = fail; });
    const targetId = await new Promise((ok) => {
      browser.onmessage = (m) => { const msg = JSON.parse(m.data); if (msg.id === 1) ok(msg.result.targetId); };
      browser.send(JSON.stringify({ id: 1, method: 'Target.createTarget', params: { url, newWindow: true, width, height } }));
    });
    browser.close();
    const target = (await (await fetch(`http://127.0.0.1:${debugPort}/json/list`)).json()).find(t => t.id === targetId);
    const ws = new WebSocket(target.webSocketDebuggerUrl);
    await new Promise((ok, fail) => { ws.onopen = ok; ws.onerror = fail; });
    return new Tab(ws);
  }
  send(method, params = {}, timeoutMs = 15000) {
    const id = ++this.id;
    return new Promise((ok) => {
      const timer = setTimeout(() => { this.pending.delete(id); ok({ error: 'timeout' }); }, timeoutMs);
      this.pending.set(id, (msg) => { clearTimeout(timer); ok(msg); });
      this.ws.send(JSON.stringify({ id, method, params }));
    });
  }
  async size({ width, height }) { await this.send('Emulation.setDeviceMetricsOverride', { width, height, deviceScaleFactor: 1, mobile: false }); }
  async go(url) { await this.send('Page.navigate', { url }); }
  async eval(expression) { return this.send('Runtime.evaluate', { expression, awaitPromise: true }); }
  async shot(file) {
    const r = await this.send('Page.captureScreenshot', { format: 'jpeg', quality: 90 }, 5000);
    if (r.result?.data) this.last = Buffer.from(r.result.data, 'base64');
    // A missed shot repeats the previous frame, so the two image sequences stay in step.
    if (this.last) writeFileSync(file, this.last);
    return !!r.result?.data;
  }
}

// ---------------------------------------------------------------------------------------------------------------------
// Main

async function main() {
  mkdirSync(outDir, { recursive: true });
  rmSync(framesDir, { recursive: true, force: true });
  rmSync(ledgerDir, { recursive: true, force: true });
  mkdirSync(framesDir, { recursive: true });
  mkdirSync(ledgerDir, { recursive: true });

  if (!flag('--skip-build')) {
    console.log('Building images from this checkout...');
    run('docker', ['build', '-f', join(repo, 'src/Milvaion.Api/Dockerfile'), '-t', 'milvaion-chaos-demo/api:local', repo]);
    run('docker', ['build', '-f', join(here, 'worker.Dockerfile'), '-t', 'milvaion-chaos-demo/worker:local', repo]);
  }

  console.log('Starting the stack...');
  compose('down', '-v', '--remove-orphans');
  compose('up', '-d', 'postgres', 'redis', 'rabbitmq', 'api');
  await waitFor('the API', live, 300000);

  const logs = run('docker', ['logs', container('api')], { quiet: true }).stdout + '';
  const setupToken = /Milvaion setup token: ([0-9a-f]+)/.exec(logs)?.[1];
  if (!setupToken) throw new Error('No setup token in the API log');

  await call('POST', 'setup/complete', { token: setupToken, password }, false);
  const login = await call('POST', 'account/login', { userName: 'rootuser', password, deviceId: 'chaos-demo' }, false);
  token = login.token.accessToken;

  compose('up', '-d', 'worker-a', 'worker-b');
  try {
    await waitFor('the workers', async () => [0, 'Active'].includes((await call('GET', 'workers/worker?workerId=chaos-demo'))?.status), 180000);
  } catch (error) {
    console.error(run('docker', ['logs', '--tail', '40', container('worker-a')], { quiet: true, allowFail: true }).stdout);
    throw error;
  }
  await sleep(5000);

  server.listen(panelPort, '127.0.0.1');

  const profile = join(tmpdir(), `chaos-demo-chrome-${Date.now()}`);
  const chrome = spawn(chromePath, [
    '--headless=new', `--remote-debugging-port=${debugPort}`, `--user-data-dir=${profile}`, '--no-first-run', '--no-default-browser-check',
    '--disable-gpu', '--hide-scrollbars', '--mute-audio', '--disable-background-timer-throttling', '--disable-renderer-backgrounding',
    '--disable-backgrounding-occluded-windows', 'about:blank',
  ], { stdio: 'ignore' });
  await waitFor('Chrome', async () => (await fetch(`http://127.0.0.1:${debugPort}/json/version`)).ok, 30000);

  const ui = await Tab.open('about:blank', UI);
  const panel = await Tab.open(`http://127.0.0.1:${panelPort}/`, PANEL);
  await ui.size(UI);
  await panel.size(PANEL);

  // Sign the dashboard in the way the login page does, then open the executions list.
  await ui.go(`${api}/login`);
  await sleep(3000);
  await ui.eval(`localStorage.setItem('accessToken', ${JSON.stringify(token)}); localStorage.setItem('refreshToken', ${JSON.stringify(login.token.refreshToken)}); localStorage.setItem('user', JSON.stringify({ id: 1, username: 'rootuser' })); localStorage.setItem('milvaion-theme', 'dark'); true`);
  await ui.go(`${api}/executions`);
  await sleep(4000);

  // Capture loop.
  let summaryMode = false;
  let switching = false;
  let capturing = true;
  recordingStart = Date.now();

  // Shots are not evenly spaced on a loaded machine, so each one keeps the time it was taken; the video is cut to those.
  const capture = (async () => {
    while (capturing) {
      const t0 = Date.now();
      refreshState();
      const at = (t0 - recordingStart) / 1000;
      if (switching) { await sleep(100); continue; }
      if (summaryMode) {
        const file = `summary_${String(timeline.summary.length).padStart(5, '0')}.jpg`;
        await panel.shot(join(framesDir, file));
        timeline.summary.push({ file, at });
      } else {
        const n = String(timeline.main.length).padStart(5, '0');
        await Promise.all([ui.shot(join(framesDir, `ui_${n}.jpg`)), panel.shot(join(framesDir, `panel_${n}.jpg`))]);
        timeline.main.push({ ui: `ui_${n}.jpg`, panel: `panel_${n}.jpg`, at });
      }
      await sleep(Math.max(0, 1000 / FPS_CAPTURE - (Date.now() - t0)));
    }
  })();

  const now = () => new Date();
  const inSeconds = (s) => new Date(Date.now() + s * 1000);

  // Scene 1: normal operation.
  caption('Two workers are running scheduled jobs');
  for (let i = 0; i < 24; i++)
    jobIds.push(await createJob(6000 + (i % 4) * 1000, inSeconds(2 + i * 0.75), `demo batch A ${i + 1}`));
  await sleep(14000);

  // Scene 2: kill a worker mid-job.
  caption('Killing worker A in the middle of its jobs');
  say(`docker kill ${container('worker-a')}`, 'cmd');
  run('docker', ['kill', container('worker-a')], { quiet: true });
  await sleep(4000);
  caption('Its unfinished jobs are redelivered to worker B and run once more');
  await sleep(14000);
  say(`docker start ${container('worker-a')}`, 'cmd');
  run('docker', ['start', container('worker-a')], { quiet: true });
  await sleep(6000);

  // Scene 3: kill the API.
  for (let i = 0; i < 16; i++)
    jobIds.push(await createJob(4000, inSeconds(8 + i * 0.5), `demo batch B ${i + 1}`));
  caption('Killing the API while jobs are queued and about to fall due');
  say(`docker kill ${container('api')}`, 'cmd');
  run('docker', ['kill', container('api')], { quiet: true });
  await sleep(4000);
  caption('Workers keep working; their status updates wait in RabbitMQ');
  await sleep(12000);
  say(`docker start ${container('api')}`, 'cmd');
  run('docker', ['start', container('api')], { quiet: true });
  await waitFor('the API to come back', live, 180000);
  say('API is live again', 'note');
  caption('API restarted: missed jobs dispatched once, the queue drains');
  await ui.go(`${api}/executions`);
  await sleep(16000);

  // Scene 4: restart PostgreSQL.
  for (let i = 0; i < 12; i++)
    jobIds.push(await createJob(8000, inSeconds(1 + i * 0.25), `demo batch C ${i + 1}`));
  await sleep(4000);
  caption('Restarting PostgreSQL while jobs run');
  say(`docker kill ${container('postgres')}`, 'cmd');
  run('docker', ['kill', container('postgres')], { quiet: true });
  await sleep(6000);
  say(`docker start ${container('postgres')}`, 'cmd');
  run('docker', ['start', container('postgres')], { quiet: true });
  await waitFor('PostgreSQL', async () => { sql('SELECT 1'); return true; }, 120000);
  say('PostgreSQL is back', 'note');
  caption('Database back: buffered statuses and logs are written');

  // Drain.
  await waitFor('every job to finish', async () => {
    const rows = sql(`SELECT count(*) FILTER (WHERE "Status" IN (0,1)), count(*) FROM "JobOccurrences"`)[0];
    return Number(rows[0]) === 0 && Number(rows[1]) >= jobIds.length;
  }, 300000);
  await sleep(3000);

  // Scene 5: the summary.
  const ids = jobIds.map(id => `'${id}'`).join(',');
  const occurrences = sql(`SELECT "Id", "JobId", "Status" FROM "JobOccurrences" WHERE "JobId" IN (${ids})`);
  const ledger = readLedger();
  const finishes = new Map();
  for (const e of ledger.filter(e => e.kind === 'F')) finishes.set(e.id, (finishes.get(e.id) ?? 0) + 1);
  const perJob = new Map();
  for (const [, jobId] of occurrences) perJob.set(jobId, (perJob.get(jobId) ?? 0) + 1);

  const completed = occurrences.filter(([, , s]) => s === '2');
  const lost = jobIds.filter(id => !occurrences.some(([oid, jid, s]) => jid === id && s === '2' && finishes.get(oid) >= 1)).length;
  const duplicated = occurrences.filter(([oid]) => (finishes.get(oid) ?? 0) > 1).length + [...perJob.values()].filter(n => n > 1).length;
  const redelivered = Number(sql(`SELECT count(DISTINCT "OccurrenceId") FROM "JobOccurrenceLogs" WHERE "Category" = 'Redelivery'`)[0][0]);

  state.summary = {
    executions: completed.length,
    lost,
    duplicated,
    note: `${jobIds.length} jobs · ${redelivered} retried after a crash · worker, API and database killed`,
  };
  writeFileSync(join(outDir, 'summary.json'), JSON.stringify({ jobs: jobIds.length, completed: completed.length, lost, duplicated, redelivered, bodyStarts: ledger.filter(e => e.kind === 'S').length, bodyFinishes: ledger.filter(e => e.kind === 'F').length, events }, null, 2));

  caption(`${completed.length} executions, ${lost} lost, ${duplicated} duplicated`);
  switching = true;
  await sleep(1500);
  await panel.size({ width: 1920, height: 1080 });
  await sleep(1000);
  summaryMode = true;
  switching = false;
  await sleep(8000);
  capturing = false;
  await capture;

  chrome.kill();
  server.close();

  if (!flag('--keep')) {
    console.log('Removing the stack...');
    compose('down', '-v', '--remove-orphans');
  }

  writeFileSync(join(framesDir, 'timeline.json'), JSON.stringify({ timeline, events }, null, 1));
  render(timeline, events);
}

// ---------------------------------------------------------------------------------------------------------------------
// Rendering

function assTime(seconds) {
  const h = Math.floor(seconds / 3600), m = Math.floor(seconds / 60) % 60, s = seconds % 60;
  return `${h}:${String(m).padStart(2, '0')}:${s.toFixed(2).padStart(5, '0')}`;
}

function render(timeline, events) {
  // The last caption announces the summary: the dashboard part ends there and the caption moves onto the summary.
  const summaryCaption = events.at(-1);
  const main = timeline.main.filter(s => s.at < summaryCaption.at);
  const mainEnd = summaryCaption.at;
  timeline = { ...timeline, main };
  events = [...events.slice(0, -1), { ...summaryCaption, at: mainEnd }];

  // Captions: each one stays until the next one starts, at most 12 seconds.
  const summaryStartAt = timeline.summary[0]?.at ?? mainEnd;
  const summaryLength = Math.max(6, (timeline.summary.at(-1)?.at ?? summaryStartAt) + 1 / FPS_CAPTURE - summaryStartAt);
  const total = mainEnd + summaryLength;
  const lines = events.map((e, i, all) => {
    const end = Math.min(all[i + 1]?.at ?? total, e.at + 12, total);
    return `Dialogue: 0,${assTime(e.at)},${assTime(end)},Caption,,0,0,0,,${e.text}`;
  });

  const ass = `[Script Info]
ScriptType: v4.00+
PlayResX: 1920
PlayResY: 1080

[V4+ Styles]
Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
Style: Caption,Segoe UI,46,&H00FFFFFF,&H00FFFFFF,&H00000000,&HB0000000,1,0,0,0,100,100,0,0,3,18,0,2,60,60,50,1

[Events]
Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
${lines.join('\n')}
`;
  writeFileSync(join(outDir, 'captions.ass'), ass);

  // ffconcat lists: every shot lasts until the next one was taken.
  const list = (shots, pick, end) => ['ffconcat version 1.0', ...shots.flatMap((shot, i) => [
    `file '${pick(shot)}'`, `duration ${((shots[i + 1]?.at ?? end) - shot.at).toFixed(3)}`]), `file '${pick(shots.at(-1))}'`].join('\n');

  const summaryStart = summaryStartAt;
  const summaryEnd = summaryStart + summaryLength;

  writeFileSync(join(framesDir, 'ui.ffconcat'), list(timeline.main, s => s.ui, mainEnd));
  writeFileSync(join(framesDir, 'panel.ffconcat'), list(timeline.main, s => s.panel, mainEnd));
  writeFileSync(join(framesDir, 'summary.ffconcat'), list(timeline.summary, s => s.file, summaryEnd));

  const video = join(outDir, 'milvaion-chaos-demo.mp4');
  const assPath = join(outDir, 'captions.ass').replace(/\\/g, '/').replace(/^([A-Za-z]):/, '$1\\:');

  run('ffmpeg', ['-y',
    '-f', 'concat', '-safe', '0', '-i', join(framesDir, 'ui.ffconcat'),
    '-f', 'concat', '-safe', '0', '-i', join(framesDir, 'panel.ffconcat'),
    '-f', 'concat', '-safe', '0', '-i', join(framesDir, 'summary.ffconcat'),
    '-filter_complex',
    `[0:v]fps=30,scale=${UI.width}:${UI.height},setsar=1[a];[1:v]fps=30,scale=${PANEL.width}:${PANEL.height},setsar=1[b];[a][b]hstack=inputs=2,trim=duration=${mainEnd.toFixed(3)},setpts=PTS-STARTPTS[main];` +
    `[2:v]fps=30,scale=1920:1080,setsar=1,trim=duration=${summaryLength.toFixed(3)},setpts=PTS-STARTPTS[end];[main][end]concat=n=2:v=1:a=0,subtitles='${assPath}',format=yuv420p[out]`,
    '-map', '[out]', '-c:v', 'libx264', '-preset', 'medium', '-crf', '20', '-r', '30', '-movflags', '+faststart', video,
  ], { quiet: true });

  console.log(`Video: ${video} (${total.toFixed(0)} s, ${timeline.main.length + timeline.summary.length} shots)`);
}

// Re-render from a finished recording: node run-demo.mjs --render-only --out <dir>
if (flag('--render-only')) {
  const saved = JSON.parse(readFileSync(join(framesDir, 'timeline.json'), 'utf8'));
  render(saved.timeline, saved.events);
  process.exit(0);
}

main().catch((error) => {
  console.error(error);
  try { if (!flag('--keep')) compose('down', '-v', '--remove-orphans'); } catch { /* best effort */ }
  process.exit(1);
});
