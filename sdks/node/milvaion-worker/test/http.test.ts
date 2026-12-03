import assert from 'node:assert/strict';
import { createServer, type IncomingMessage, type Server, type ServerResponse } from 'node:http';
import net from 'node:net';
import { after, afterEach, describe, it } from 'node:test';
import { PermanentJobError } from '../src/errors.ts';
import { resolveWorkerOptions, workerOptionsFromEnv, type Logger, type WorkerOptions } from '../src/options.ts';
import { JobOccurrenceStatus as S } from '../src/protocol.ts';
import { MilvaionWorker } from '../src/worker.ts';
import { JobId, OccurrenceId } from './helpers.ts';

const ApiKey = 'test-gateway-key-0123456789';

interface Recorded {
  method: string;
  path: string;
  query: URLSearchParams;
  headers: IncomingMessage['headers'];
  body: any;
}

type Answer = { status?: number; body?: unknown } | undefined;
/** A custom answer; a promise holds the request until it resolves. */
type Handler = (request: Recorded) => Answer | Promise<Answer>;

/** In-process stand-in for the API's worker gateway. Lease and cancellation requests are held like long polls. */
class FakeGateway {
  readonly requests: Recorded[] = [];
  readonly handlers = new Map<string, Handler>();
  leaseSeconds = 60;
  private readonly jobs: Array<Record<string, unknown>> = [];
  private readonly cancelled = new Set<string>();
  private leaseWaiters: Array<{ request: Recorded; response: ServerResponse; timer: NodeJS.Timeout }> = [];
  private cancelWaiters: Array<{ request: Recorded; response: ServerResponse; timer: NodeJS.Timeout }> = [];
  private nextId = 1;
  private readonly server: Server;
  private readonly waiters: Array<() => void> = [];
  url = '';

  constructor() {
    this.server = createServer((req, res) => {
      const chunks: Buffer[] = [];

      req.on('data', chunk => chunks.push(chunk));
      req.on('end', () => {
        const url = new URL(req.url ?? '/', 'http://localhost');
        const text = Buffer.concat(chunks).toString('utf8');
        const request: Recorded = {
          method: req.method ?? 'GET',
          path: url.pathname.replace('/base/api/v1/worker-gateway/', ''),
          query: url.searchParams,
          headers: req.headers,
          body: text ? JSON.parse(text) : null,
        };

        this.requests.push(request);
        this.route(request, res);
        this.waiters.splice(0).forEach(wake => wake());
      });
    });
  }

  async start(): Promise<this> {
    await new Promise<void>(resolve => this.server.listen(0, '127.0.0.1', resolve));
    const { port } = this.server.address() as net.AddressInfo;

    this.url = `http://127.0.0.1:${port}/base/`;

    return this;
  }

  async stop(): Promise<void> {
    for (const waiter of [...this.leaseWaiters, ...this.cancelWaiters]) {
      clearTimeout(waiter.timer);
      waiter.response.destroy();
    }

    this.leaseWaiters = [];
    this.cancelWaiters = [];
    this.server.closeAllConnections();
    await new Promise<void>(resolve => this.server.close(() => resolve()));
  }

  /** Queues a job and hands it to a waiting lease request. Returns its message id. */
  enqueue(job: Record<string, unknown>, lease: { retryCount?: number; redelivered?: boolean; occurrenceId?: string; id?: number; leaseId?: string } = {}): number {
    const id = lease.id ?? this.nextId++;

    this.jobs.push({
      id,
      leaseId: lease.leaseId ?? `00000000-0000-0000-0000-${String(id).padStart(12, '0')}`,
      occurrenceId: lease.occurrenceId ?? OccurrenceId,
      retryCount: lease.retryCount ?? 0,
      redelivered: lease.redelivered ?? false,
      body: JSON.stringify({ id: JobId, displayName: 'Test', jobNameInWorker: 'TestJob', jobData: null, ...job }),
    });

    const waiter = this.leaseWaiters.shift();

    if (waiter) {
      clearTimeout(waiter.timer);
      this.answerLease(waiter.request, waiter.response);
    }

    return id;
  }

  cancel(occurrenceId: string): void {
    this.cancelled.add(occurrenceId.toLowerCase());

    for (const waiter of this.cancelWaiters.splice(0)) {
      clearTimeout(waiter.timer);
      this.answerCancellations(waiter.request, waiter.response);
    }
  }

  to(path: string): Recorded[] {
    return this.requests.filter(r => r.path === path);
  }

  statuses(): number[] {
    return this.to('status').map(r => r.body.status);
  }

  /** Resolves once `predicate` holds, checked after every request. */
  async waitFor(predicate: () => boolean, timeoutMs = 5000): Promise<void> {
    const deadline = Date.now() + timeoutMs;

    while (!predicate()) {
      if (Date.now() > deadline)
        throw new Error(`Timed out. Requests: ${this.requests.map(r => r.path).join(', ')}`);

      await new Promise<void>(resolve => {
        const timer = setTimeout(resolve, 50);

        this.waiters.push(() => {
          clearTimeout(timer);
          resolve();
        });
      });
    }
  }

  private route(request: Recorded, response: ServerResponse): void {
    if (request.headers['x-apikey'] !== ApiKey)
      return send(response, 401, { message: 'Bad key.' });

    const custom = this.handlers.get(request.path)?.(request);

    if (custom instanceof Promise) {
      void custom.then(answer => (answer ? send(response, answer.status ?? 200, answer.body ?? { accepted: 1 }) : this.answer(request, response)));
      return;
    }

    if (custom)
      return send(response, custom.status ?? 200, custom.body ?? { accepted: 1 });

    this.answer(request, response);
  }

  private answer(request: Recorded, response: ServerResponse): void {
    switch (request.path) {
      case 'lease':
        if (this.jobs.length > 0)
          return this.answerLease(request, response);

        return void this.leaseWaiters.push({
          request,
          response,
          timer: setTimeout(() => {
            this.leaseWaiters = this.leaseWaiters.filter(w => w.response !== response);
            send(response, 200, { leaseSeconds: this.leaseSeconds, jobs: [] });
          }, request.body.waitSeconds * 1000),
        });

      case 'cancellations':
        if (request.body.occurrenceIds.some((id: string) => this.cancelled.has(id.toLowerCase())))
          return this.answerCancellations(request, response);

        return void this.cancelWaiters.push({
          request,
          response,
          timer: setTimeout(() => {
            this.cancelWaiters = this.cancelWaiters.filter(w => w.response !== response);
            send(response, 200, { occurrenceIds: [] });
          }, Math.min(request.body.waitSeconds, 1) * 1000),
        });

      case 'renew':
        return send(response, 200, { renewed: request.body.leases.length });

      default:
        return send(response, 200, { accepted: 1 });
    }
  }

  private answerLease(request: Recorded, response: ServerResponse): void {
    const jobs = this.jobs.splice(0, request.body.maxJobs);

    send(response, 200, { leaseSeconds: this.leaseSeconds, jobs });
  }

  private answerCancellations(request: Recorded, response: ServerResponse): void {
    const ids = request.body.occurrenceIds.filter((id: string) => this.cancelled.has(id.toLowerCase()));

    ids.forEach((id: string) => this.cancelled.delete(id.toLowerCase()));
    send(response, 200, { occurrenceIds: ids });
  }
}

function send(response: ServerResponse, status: number, body: unknown): void {
  response.writeHead(status, { 'Content-Type': 'application/json' });
  response.end(JSON.stringify(body));
}

/** Collects everything the SDK logs, so tests can check that the API key never appears. */
function recordingLogger(): Logger & { lines: string[] } {
  const lines: string[] = [];
  const record = (message: string, ...args: unknown[]) => {
    lines.push([message, ...args.map(arg => (arg instanceof Error ? `${arg.message} ${arg.stack}` : String(arg)))].join(' '));
  };

  return { lines, debug: record, info: record, warn: record, error: record };
}

const workers: MilvaionWorker[] = [];
const gateways: FakeGateway[] = [];

afterEach(async () => {
  await Promise.all(workers.splice(0).map(worker => worker.stop()));
  await Promise.all(gateways.splice(0).map(gateway => gateway.stop()));
});

async function startWorker(handler: (ctx: any) => unknown, options: Partial<WorkerOptions> = {}, jobOptions = {}) {
  const gateway = await new FakeGateway().start();
  const logger = recordingLogger();

  gateways.push(gateway);

  const worker = new MilvaionWorker({
    workerId: 'node-http-worker',
    instanceId: 'node-http-worker-abcd1234',
    transport: 'http',
    http: { baseUrl: gateway.url, apiKey: ApiKey, leaseWaitSeconds: 1, requestTimeoutSeconds: 5 },
    jobHeartbeatIntervalSeconds: 0,
    heartbeatIntervalSeconds: 60,
    shutdownTimeoutSeconds: 1,
    logger,
    ...options,
  });

  worker.addJob('TestJob', handler, jobOptions);
  workers.push(worker);
  await worker.start();

  return { worker, gateway, logger };
}

describe('HTTP transport options', () => {
  it('requires an http(s) base URL and an API key, and keeps the key out of errors', () => {
    assert.throws(() => resolveWorkerOptions({ workerId: 'w', transport: 'http', http: { apiKey: ApiKey } }), /baseUrl/);
    assert.throws(() => resolveWorkerOptions({ workerId: 'w', transport: 'http', http: { baseUrl: 'ftp://x', apiKey: ApiKey } }), /baseUrl/);

    try {
      resolveWorkerOptions({ workerId: 'w', transport: 'http', http: { baseUrl: 'https://api.example.com' } });
      assert.fail('expected an error');
    } catch (error) {
      assert.match((error as Error).message, /apiKey is required/);
    }
  });

  it('applies the defaults, caps the lease wait at 30s and drops Redis', () => {
    const options = resolveWorkerOptions({
      workerId: 'w',
      transport: 'http',
      http: { baseUrl: 'https://api.example.com/milvaion/', apiKey: ApiKey },
      redis: { url: 'redis://localhost:6379' },
    });

    assert.deepEqual(options.http, { baseUrl: 'https://api.example.com/milvaion', apiKey: ApiKey, requestTimeoutSeconds: 30, leaseWaitSeconds: 20 });
    assert.equal(options.redis, false);
    assert.equal(resolveWorkerOptions({ workerId: 'w', transport: 'http', http: { baseUrl: 'http://x', apiKey: 'k', leaseWaitSeconds: 90 } }).http?.leaseWaitSeconds, 30);
  });

  it('reads the gateway settings from the environment', () => {
    const options = workerOptionsFromEnv({}, {
      MILVAION_WORKER_ID: 'env-worker',
      MILVAION_TRANSPORT: 'http',
      MILVAION_BASE_URL: 'https://api.example.com',
      MILVAION_API_KEY: ApiKey,
      MILVAION_HTTP_REQUEST_TIMEOUT_SECONDS: '10',
      MILVAION_HTTP_LEASE_WAIT_SECONDS: '5',
    });

    assert.equal(options.transport, 'http');
    assert.deepEqual(options.http, { baseUrl: 'https://api.example.com', apiKey: ApiKey, requestTimeoutSeconds: 10, leaseWaitSeconds: 5 });
    assert.throws(() => workerOptionsFromEnv({}, { MILVAION_TRANSPORT: 'smtp' }), /'rabbitmq', 'kafka' or 'http'/);
  });
});

describe('HTTP transport', () => {
  it('registers, leases a job, runs it and acks it, sending the API key on every request', async () => {
    const { gateway, logger } = await startWorker(ctx => {
      ctx.log('hello from the job');

      return { ok: true };
    });

    const id = gateway.enqueue({});

    await gateway.waitFor(() => gateway.to('settle').length === 1 && gateway.to('logs').length > 0);

    const register = gateway.to('register')[0]!;

    assert.equal(register.body.workerId, 'node-http-worker');
    assert.deepEqual(register.body.jobTypes, ['TestJob']);
    assert.ok(gateway.to('heartbeat').length >= 1);
    assert.ok(gateway.requests.findIndex(r => r.path === 'register') < gateway.requests.findIndex(r => r.path === 'lease'));

    const lease = gateway.to('lease')[0]!;

    assert.equal(lease.body.workerId, 'node-http-worker');
    assert.equal(lease.body.instanceId, 'node-http-worker-abcd1234');
    assert.equal(lease.body.waitSeconds, 1);
    assert.ok(lease.body.maxJobs >= 1 && lease.body.maxJobs <= 20);
    assert.deepEqual(lease.body.excludedJobTypes, []);

    const settle = gateway.to('settle')[0]!.body;

    assert.deepEqual(settle, { workerId: 'node-http-worker', id, leaseId: '00000000-0000-0000-0000-000000000001', settlement: 0 });
    assert.deepEqual(gateway.statuses(), [S.Running, S.Completed]);
    assert.equal(gateway.to('status')[1]!.body.result, '{"ok":true}');
    assert.equal(gateway.to('status')[1]!.body.occurrenceId, OccurrenceId);

    const logs = gateway.to('logs');

    assert.equal(logs[0]!.query.get('workerId'), 'node-http-worker');
    assert.ok(logs.flatMap(r => r.body.logs).some((l: any) => l.log.message === 'hello from the job'));

    for (const request of gateway.requests)
      assert.equal(request.headers['x-apikey'], ApiKey);

    assert.ok(!logger.lines.some(line => line.includes(ApiKey)), 'the API key must never be logged');
  });

  it('settles a failing job as a retry with the backoff delay and the retry counts', async () => {
    const { gateway } = await startWorker(() => {
      throw new Error('boom');
    }, {}, { maxRetries: 3, baseRetryDelaySeconds: 7 });

    gateway.enqueue({}, { retryCount: 1 });

    await gateway.waitFor(() => gateway.to('settle').length === 1);

    const settle = gateway.to('settle')[0]!.body;

    assert.equal(settle.settlement, 2);
    assert.equal(settle.retryCount, 2);
    assert.equal(settle.maxRetries, 3);
    assert.equal(settle.delaySeconds, 14);
  });

  it('dead-letters a job after its last retry', async () => {
    const { gateway } = await startWorker(() => {
      throw new Error('still failing');
    }, {}, { maxRetries: 2 });

    gateway.enqueue({}, { retryCount: 2 });

    await gateway.waitFor(() => gateway.to('settle').length === 1);

    const settle = gateway.to('settle')[0]!.body;

    assert.equal(settle.settlement, 3);
    assert.equal(settle.retryCount, 2);
    assert.equal(settle.maxRetries, 2);
    assert.equal(settle.status, S.Failed);
    assert.match(settle.exception, /Max retries \(2\) exceeded.*still failing/s);
  });

  it('dead-letters a permanent failure without retrying', async () => {
    const { gateway } = await startWorker(() => {
      throw new PermanentJobError('bad data');
    });

    gateway.enqueue({});

    await gateway.waitFor(() => gateway.to('settle').length === 1);

    const settle = gateway.to('settle')[0]!.body;

    assert.equal(settle.settlement, 3);
    assert.equal(settle.maxRetries, 0);
    assert.equal(settle.status, S.Failed);
    assert.ok(settle.exception.startsWith('[PERMANENT FAILURE] '));
    assert.match(settle.exception, /bad data/);
    assert.deepEqual(gateway.statuses(), [S.Running, S.Failed]);
  });

  it('does not crash on a 409 when settling and keeps leasing', async () => {
    let runs = 0;
    const { gateway, worker } = await startWorker(() => {
      runs++;

      return 'done';
    });
    let conflicts = 0;

    gateway.handlers.set('settle', () => (conflicts++ === 0 ? { status: 409, body: { message: 'The lease is not held.' } } : undefined));

    gateway.enqueue({});
    await gateway.waitFor(() => gateway.to('settle').length === 1);

    gateway.enqueue({});
    await gateway.waitFor(() => gateway.to('settle').length === 2);

    await gateway.waitFor(() => worker.runningJobs === 0);

    assert.equal(runs, 2);
    assert.equal(gateway.to('settle').length, 2, 'a 409 is not retried');
  });

  it('stops a running job when the cancellations endpoint names it', async () => {
    const { gateway } = await startWorker(ctx => new Promise((_, reject) => {
      ctx.signal.addEventListener('abort', () => reject(ctx.signal.reason), { once: true });
    }));

    gateway.enqueue({});
    await gateway.waitFor(() => gateway.statuses().includes(S.Running));
    await gateway.waitFor(() => gateway.to('cancellations').some(r => r.body.occurrenceIds.includes(OccurrenceId)));

    gateway.cancel(OccurrenceId);

    await gateway.waitFor(() => gateway.to('settle').length === 1);

    assert.ok(gateway.statuses().includes(S.Cancelled));
    assert.equal(gateway.to('settle')[0]!.body.settlement, 0);
    assert.equal(gateway.to('cancellations')[0]!.body.workerId, 'node-http-worker');
  });

  it('renews leases every third of leaseSeconds while a job runs', async () => {
    const gatewayLeaseSeconds = 3;
    let release!: () => void;
    const { gateway } = await startWorker(() => new Promise<void>(resolve => { release = resolve; }));

    gateway.leaseSeconds = gatewayLeaseSeconds;
    gateway.enqueue({});

    await gateway.waitFor(() => gateway.to('renew').length >= 1 && typeof release === 'function', 4000);
    release();
    await gateway.waitFor(() => gateway.to('settle').length === 1);

    assert.deepEqual(gateway.to('renew')[0]!.body, { workerId: 'node-http-worker', leases: [{ id: 1, leaseId: '00000000-0000-0000-0000-000000000001' }] });
  });

  it('keeps running a job delivered again under a new lease instead of starting it twice', async () => {
    let runs = 0;
    let release!: () => void;
    const { gateway, logger, worker } = await startWorker(() => {
      runs++;

      return new Promise<void>(resolve => { release = resolve; });
    });
    const newLeaseId = '00000000-0000-0000-0000-0000000000aa';

    const id = gateway.enqueue({});
    await gateway.waitFor(() => gateway.statuses().includes(S.Running) && typeof release === 'function');

    // The lease expired while the job ran (the API was away); the gateway hands the same message out again.
    gateway.enqueue({}, { id, leaseId: newLeaseId, redelivered: true });
    await gateway.waitFor(() => logger.lines.some(line => line.includes('was delivered again while it still runs here')));

    release();
    await gateway.waitFor(() => gateway.to('settle').length >= 1);
    await gateway.waitFor(() => worker.runningJobs === 0);

    assert.equal(runs, 1, 'the body ran once');
    assert.equal(gateway.to('settle').length, 1);
    assert.deepEqual(gateway.to('settle')[0]!.body, { workerId: 'node-http-worker', id, leaseId: newLeaseId, settlement: 0 });
  });

  it('cancels a job whose lease another instance took over, without settling it or sending its final status', async () => {
    let started = false;
    const { gateway, logger, worker } = await startWorker(() => {
      started = true;

      // Ignores its signal: it is abandoned as well.
      return new Promise(() => {});
    });

    gateway.leaseSeconds = 3;
    gateway.handlers.set('renew', request => ({ body: { renewed: 0, lost: request.body.leases.map((l: { id: number }) => l.id) } }));

    const id = gateway.enqueue({});

    await gateway.waitFor(() => started && gateway.to('renew').length >= 1, 4000);
    await gateway.waitFor(() => worker.runningJobs === 0);

    assert.ok(logger.lines.some(line => line.includes(`Lost the lease of job message ${id} (occurrence ${OccurrenceId}) to another instance. Cancelling its run.`)), logger.lines.join('\n'));
    assert.equal(gateway.to('settle').length, 0, 'nothing is settled under a lost lease');
    assert.deepEqual(gateway.statuses(), [S.Running], 'no final status for a run whose lease was lost');
  });

  it('does not cancel a job when the lease named lost was already replaced by a new delivery', async () => {
    let runs = 0;
    let release!: () => void;
    const { gateway, logger, worker } = await startWorker(ctx => {
      runs++;

      return new Promise<void>((resolve, reject) => {
        release = resolve;
        ctx.signal.addEventListener('abort', () => reject(ctx.signal.reason), { once: true });
      });
    });
    const newLeaseId = '00000000-0000-0000-0000-0000000000bb';
    let first = true;

    gateway.leaseSeconds = 3;

    const id = gateway.enqueue({});

    // The first renew is answered only after the job was delivered again under a new lease: the old lease is lost.
    gateway.handlers.set('renew', async request => {
      if (!first)
        return undefined;

      first = false;
      gateway.enqueue({}, { id, leaseId: newLeaseId, redelivered: true });
      await gateway.waitFor(() => logger.lines.some(line => line.includes('was delivered again while it still runs here')));

      return { body: { renewed: 0, lost: request.body.leases.map((l: { id: number }) => l.id) } };
    });

    await gateway.waitFor(() => gateway.to('renew').length >= 2, 6000);

    assert.ok(!logger.lines.some(line => line.includes('to another instance')), logger.lines.join('\n'));
    assert.equal(gateway.to('renew').at(-1)!.body.leases[0].leaseId, newLeaseId);

    release();
    await gateway.waitFor(() => gateway.to('settle').length === 1);
    await gateway.waitFor(() => worker.runningJobs === 0);

    assert.equal(runs, 1);
    assert.deepEqual(gateway.to('settle')[0]!.body, { workerId: 'node-http-worker', id, leaseId: newLeaseId, settlement: 0 });
    assert.deepEqual(gateway.statuses(), [S.Running, S.Completed]);
  });

  it('leaves job types at their limit out of the lease request', async () => {
    let release!: () => void;
    const { gateway } = await startWorker(() => new Promise<void>(resolve => { release = resolve; }), {}, { maxParallelJobs: 1 });

    gateway.enqueue({});
    await gateway.waitFor(() => gateway.to('lease').some(r => r.body.excludedJobTypes.includes('TestJob')));
    await gateway.waitFor(() => typeof release === 'function');

    release();
    await gateway.waitFor(() => gateway.to('settle').length === 1);
  });

  it('requeues a job that is still running when the worker stops', async () => {
    const { gateway, worker } = await startWorker(ctx => new Promise((_, reject) => {
      ctx.signal.addEventListener('abort', () => reject(ctx.signal.reason), { once: true });
    }));

    gateway.enqueue({});
    await gateway.waitFor(() => gateway.statuses().includes(S.Running));

    await worker.stop();

    assert.equal(gateway.to('settle')[0]!.body.settlement, 1);
    assert.equal(gateway.to('heartbeat').at(-1)!.body.isStopping, true);
  });

  it('fails to start with a clear error when the key is refused', async () => {
    const gateway = await new FakeGateway().start();

    gateways.push(gateway);

    const worker = new MilvaionWorker({
      workerId: 'w',
      transport: 'http',
      http: { baseUrl: gateway.url, apiKey: 'wrong-key' },
      logger: recordingLogger(),
    });

    worker.addJob('TestJob', () => undefined);

    await assert.rejects(worker.start(), /answered 401 to ping/);
  });

  it('retries API errors instead of stopping the worker', async () => {
    const { gateway } = await startWorker(() => 'ok');
    let failures = 0;

    gateway.handlers.set('status', () => (failures++ < 1 ? { status: 503, body: { message: 'Busy.' } } : undefined));
    gateway.enqueue({});

    await gateway.waitFor(() => gateway.to('settle').length === 1, 8000);

    assert.deepEqual(gateway.to('status').filter(r => r.body.status === S.Running).length, 2, 'the 503 was retried');
  });
});

describe('HTTP transport without broker or Redis', () => {
  const connections: string[] = [];
  let sentinel: net.Server;

  after(() => sentinel?.close());

  it('never connects to RabbitMQ, Kafka or Redis', async () => {
    sentinel = net.createServer(socket => {
      connections.push('connection');
      socket.destroy();
    });
    await new Promise<void>(resolve => sentinel.listen(0, '127.0.0.1', resolve));
    const { port } = sentinel.address() as net.AddressInfo;

    const { gateway } = await startWorker(() => 'ok', {
      rabbitmq: { url: `amqp://guest:guest@127.0.0.1:${port}/` },
      redis: { url: `redis://127.0.0.1:${port}` },
      kafka: { brokers: [`127.0.0.1:${port}`] },
    });

    gateway.enqueue({});
    await gateway.waitFor(() => gateway.to('settle').length === 1);

    assert.deepEqual(connections, []);
  });
});
