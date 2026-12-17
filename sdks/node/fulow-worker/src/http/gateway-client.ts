import type { Logger, ResolvedHttpOptions } from '../options.ts';

/**
 * Wire shapes of the API's `/api/v1/worker-gateway`. Names are camelCase and enums are numbers,
 * as in the API's `GatewayJson` settings.
 */
export const GatewaySettlement = {
  Ack: 0,
  Requeue: 1,
  Retry: 2,
  DeadLetter: 3,
} as const;

export type GatewaySettlement = (typeof GatewaySettlement)[keyof typeof GatewaySettlement];

export interface GatewayLease {
  id: number;
  leaseId: string;
}

export interface GatewayJob extends GatewayLease {
  occurrenceId: string;
  retryCount: number;
  redelivered: boolean;
  /** The scheduled job as JSON, in the same shape as a job message on RabbitMQ or Kafka. */
  body: string;
}

export interface GatewayRenewResponse {
  /** How many of the leases were still held and were renewed. */
  renewed: number;
  /** Message ids whose lease was no longer held by this instance. Empty on API versions that do not send it. */
  lost: number[];
}

export interface GatewayLeaseResponse {
  leaseSeconds: number;
  jobs: GatewayJob[];
}

export interface GatewaySettleRequest {
  settlement: GatewaySettlement;
  /** Retry: retries made including the next one. Dead letter: retries made. */
  retryCount?: number;
  /** Allowed retries. 0 on a permanent failure. */
  maxRetries?: number;
  /** Retry: delay before the next attempt. */
  delaySeconds?: number;
  /** Dead letter: the failure. */
  exception?: string | null;
  /** Dead letter: final occurrence status. */
  status?: number;
}

/** The gateway answered with an error status. */
export class WorkerGatewayError extends Error {
  readonly status: number;

  constructor(status: number, message: string) {
    super(message);
    this.name = 'WorkerGatewayError';
    this.status = status;
  }
}

/** The gateway did not answer in time, or could not be reached. */
export class WorkerGatewayUnavailableError extends Error {
  constructor(message: string, cause?: unknown) {
    super(message, { cause });
    this.name = 'WorkerGatewayUnavailableError';
  }
}

const Attempts = 3;

/** Talks to the API's worker gateway with the built-in `fetch`. The API key is sent only in the `X-ApiKey` header. */
export class WorkerGatewayClient {
  private readonly root: string;
  private readonly apiKey: string;
  private readonly requestTimeoutMs: number;
  private readonly workerId: string;
  private readonly instanceId: string;
  private readonly logger: Logger;
  readonly leaseWaitSeconds: number;

  constructor(options: ResolvedHttpOptions, workerId: string, logger: Logger, instanceId: string) {
    this.root = `${options.baseUrl}/api/v1/worker-gateway/`;
    this.apiKey = options.apiKey;
    this.requestTimeoutMs = Math.max(1, options.requestTimeoutSeconds) * 1000;
    this.leaseWaitSeconds = Math.min(30, Math.max(0, Math.trunc(options.leaseWaitSeconds)));
    this.workerId = workerId;
    this.instanceId = instanceId;
    this.logger = logger;
  }

  /** Checks that the gateway answers and accepts the key. */
  async ping(signal?: AbortSignal): Promise<void> {
    await this.send('GET', 'ping', undefined, 0, signal);
  }

  register(message: object, signal?: AbortSignal): Promise<void> {
    return this.postWithRetry('register', message, Attempts, signal);
  }

  /** A late heartbeat is worthless, the next one replaces it: tried once. */
  heartbeat(message: object, signal?: AbortSignal): Promise<void> {
    return this.postWithRetry('heartbeat', message, 1, signal);
  }

  status(message: object, signal?: AbortSignal): Promise<void> {
    return this.postWithRetry('status', message, Attempts, signal);
  }

  logs(batch: object, signal?: AbortSignal): Promise<void> {
    return this.postWithRetry(`logs?workerId=${encodeURIComponent(this.workerId)}`, batch, Attempts, signal);
  }

  async lease(maxJobs: number, excludedJobTypes: string[], signal?: AbortSignal): Promise<GatewayLeaseResponse> {
    const response = await this.send('POST', 'lease', {
      workerId: this.workerId,
      // The holder of the leases: the API refuses settles and status updates of a lease another instance took over.
      instanceId: this.instanceId,
      maxJobs,
      waitSeconds: this.leaseWaitSeconds,
      excludedJobTypes,
    }, this.leaseWaitSeconds, signal) as Partial<GatewayLeaseResponse> | null;

    return { leaseSeconds: Number(response?.leaseSeconds) || 0, jobs: Array.isArray(response?.jobs) ? response.jobs : [] };
  }

  /** Renews leases. Returns how many were still held, and the message ids whose lease was lost. */
  async renew(leases: GatewayLease[], signal?: AbortSignal): Promise<GatewayRenewResponse> {
    const response = await this.send('POST', 'renew', { workerId: this.workerId, leases }, 0, signal) as Partial<GatewayRenewResponse> | null;

    return {
      renewed: Number(response?.renewed) || 0,
      lost: Array.isArray(response?.lost) ? response.lost.map(Number).filter(Number.isFinite) : [],
    };
  }

  /** Settles a job. Returns false when the lease is not held any more (409): the job is delivered again. */
  async settle(lease: GatewayLease, request: GatewaySettleRequest, signal?: AbortSignal): Promise<boolean> {
    try {
      await this.postWithRetry('settle', { workerId: this.workerId, id: lease.id, leaseId: lease.leaseId, ...request }, Attempts, signal);

      return true;
    } catch (error) {
      if (error instanceof WorkerGatewayError && error.status === 409)
        return false;

      throw error;
    }
  }

  /** Waits up to `waitSeconds` for cancellations of the given occurrences. */
  async cancellations(occurrenceIds: string[], waitSeconds: number, signal?: AbortSignal): Promise<string[]> {
    const response = await this.send('POST', 'cancellations', { workerId: this.workerId, occurrenceIds, waitSeconds }, waitSeconds, signal) as { occurrenceIds?: string[] } | null;

    return Array.isArray(response?.occurrenceIds) ? response.occurrenceIds : [];
  }

  private async postWithRetry(path: string, body: object, attempts: number, signal?: AbortSignal): Promise<void> {
    for (let attempt = 1; ; attempt++) {
      try {
        await this.send('POST', path, body, 0, signal);
        return;
      } catch (error) {
        if (attempt >= attempts || !isTransient(error) || signal?.aborted)
          throw error;

        this.logger.debug(`Gateway request ${pathOnly(path)} failed (attempt ${attempt}/${attempts}): ${(error as Error).message}`);

        await sleep(attempt * 1000, signal);
      }
    }
  }

  private async send(method: 'GET' | 'POST', path: string, body: object | undefined, waitSeconds: number, signal?: AbortSignal): Promise<unknown> {
    const timeout = AbortSignal.timeout(waitSeconds * 1000 + this.requestTimeoutMs);
    const combined = signal ? AbortSignal.any([signal, timeout]) : timeout;
    const name = pathOnly(path);
    let status: number;
    let text: string;

    try {
      const response = await fetch(this.root + path, {
        method,
        headers: {
          'X-ApiKey': this.apiKey,
          Accept: 'application/json',
          ...(body !== undefined ? { 'Content-Type': 'application/json; charset=utf-8' } : {}),
        },
        body: body !== undefined ? JSON.stringify(body) : undefined,
        // A redirect would send the API key to another address.
        redirect: 'manual',
        signal: combined,
      });

      status = response.status;
      text = await response.text();
    } catch (error) {
      if (signal?.aborted)
        throw signal.reason ?? error;

      if (timeout.aborted)
        throw new WorkerGatewayUnavailableError(`The worker gateway did not answer ${name} in time.`, error);

      throw new WorkerGatewayUnavailableError(`Could not reach the worker gateway (${name}): ${describe(error)}`, error);
    }

    if (status < 200 || status >= 300)
      throw new WorkerGatewayError(status, `The worker gateway answered ${status} to ${name}${readMessage(text)}`);

    if (!text)
      return null;

    try {
      return JSON.parse(text);
    } catch {
      throw new WorkerGatewayError(status, `The worker gateway answered ${name} with a body that is not JSON.`);
    }
  }
}

export function isTransient(error: unknown): boolean {
  return error instanceof WorkerGatewayUnavailableError
    || (error instanceof WorkerGatewayError && (error.status >= 500 || error.status === 429));
}

/** Waits `ms`, or rejects when `signal` is aborted. */
export function sleep(ms: number, signal?: AbortSignal): Promise<void> {
  return new Promise((resolve, reject) => {
    if (signal?.aborted)
      return reject(signal.reason);

    const timer = setTimeout(() => {
      signal?.removeEventListener('abort', onAbort);
      resolve();
    }, ms);

    const onAbort = () => {
      clearTimeout(timer);
      reject(signal!.reason);
    };

    signal?.addEventListener('abort', onAbort, { once: true });
  });
}

function pathOnly(path: string): string {
  return path.split('?')[0]!;
}

function readMessage(text: string): string {
  try {
    const message = (JSON.parse(text) as { message?: unknown })?.message;

    return typeof message === 'string' && message ? `: ${message}` : '.';
  } catch {
    return '.';
  }
}

function describe(error: unknown): string {
  const cause = (error as { cause?: { code?: string; message?: string } })?.cause;

  return cause?.code ?? cause?.message ?? (error instanceof Error ? error.message : String(error));
}
