import type { Redis } from 'ioredis';
import { createRedisClient } from './cancellation.ts';
import type { Logger, ResolvedWorkerOptions } from './options.ts';
import { withTimeout } from './transport.ts';

const MinimumCheckSeconds = 10;
const ConnectTimeoutMs = 5000;

export interface ForgottenWorkerCheckDeps {
  /** The API's Redis key prefix, e.g. `Milvaion:JobScheduler:`. */
  keyPrefix: string;
  workerId: string;
  instanceId: string;
  heartbeatIntervalSeconds: number;
  logger: Logger;
  /** Whether all keys exist; `undefined` when Redis is not connected, which skips the check. */
  keysExist(keys: string[]): Promise<boolean | undefined>;
  /** Sends the registration sent at startup again. */
  register(): Promise<void>;
  /** Overridable for tests. */
  now?: () => number;
}

/**
 * Registers again when the scheduler no longer knows this instance. RabbitMQ only.
 *
 * Over RabbitMQ a heartbeat gets no answer, and the API drops heartbeats of instances it does not know. An instance is
 * forgotten when Redis loses its data, or when the API removes it after its heartbeats stopped for a while (a long
 * broker outage). It then never came back by itself: its jobs were skipped as having no worker until it was restarted.
 * Both keys of the API's worker store are checked: a heartbeat recreates the instance key, not the worker key with the
 * job types and limits. Over HTTP the gateway answers a forgotten worker with 403 and the transport registers again.
 */
export class ForgottenWorkerCheck {
  private readonly deps: ForgottenWorkerCheckDeps;
  private readonly now: () => number;
  private readonly intervalMs: number;
  private readonly keys: string[];
  // The first check waits one interval, so the API has processed the registration sent at startup.
  private lastCheck: number;

  constructor(deps: ForgottenWorkerCheckDeps) {
    this.deps = deps;
    this.now = deps.now ?? Date.now;
    this.intervalMs = Math.max(MinimumCheckSeconds, deps.heartbeatIntervalSeconds) * 1000;
    this.keys = [
      `${deps.keyPrefix}workers:${deps.workerId}`,
      `${deps.keyPrefix}workers:${deps.workerId}:instances:${deps.instanceId}`,
    ];
    this.lastCheck = this.now();
  }

  /** Runs after the instance heartbeats were sent; checks at most once an interval. */
  async afterHeartbeat(): Promise<void> {
    if (this.now() - this.lastCheck < this.intervalMs)
      return;

    this.lastCheck = this.now();

    if (await this.deps.keysExist(this.keys) !== false)
      return;

    this.deps.logger.warn(`The scheduler does not know worker instance ${this.deps.instanceId} any more. Registering again.`);

    await this.deps.register();
  }
}

/**
 * Checks keys on a regular Redis connection of its own: the cancellation listener's connection is a subscriber and
 * cannot run EXISTS. Connected on first use, closed with `close`.
 */
export class RedisKeyChecker {
  private readonly options: Exclude<ResolvedWorkerOptions['redis'], false>;
  private readonly logger: Logger;
  private client: Redis | null = null;
  private closed = false;

  constructor(options: Exclude<ResolvedWorkerOptions['redis'], false>, logger: Logger) {
    this.options = options;
    this.logger = logger;
  }

  /** Whether all keys exist; `undefined` while Redis cannot be reached. */
  async keysExist(keys: string[]): Promise<boolean | undefined> {
    if (this.closed)
      return undefined;

    if (!this.client) {
      const client = createRedisClient(this.options, {
        lazyConnect: true,
        // Fail at once while disconnected: the check runs again on a later heartbeat.
        enableOfflineQueue: false,
        maxRetriesPerRequest: 1,
      });

      client.on('error', error => this.logger.debug(`Redis key check connection error: ${error.message}`));
      this.client = client;

      try {
        await withTimeout(client.connect(), ConnectTimeoutMs, 'Timed out connecting to Redis.');
      } catch {
        // It keeps reconnecting in the background.
        return undefined;
      }
    }

    if (this.client.status !== 'ready')
      return undefined;

    try {
      return await this.client.exists(...keys) === keys.length;
    } catch {
      return undefined;
    }
  }

  async close(): Promise<void> {
    const client = this.client;

    this.closed = true;
    this.client = null;

    if (!client)
      return;

    try {
      await client.quit();
    } catch {
      client.disconnect();
    }
  }
}
