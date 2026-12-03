import type { CancellationRegistry } from '../cancellation.ts';
import type { Logger, ResolvedWorkerOptions } from '../options.ts';
import { parseJob, type DeadLetterRequest, type Delivery, type JobOutput, type RegisteredJob, type RetryRequest } from '../processor.ts';
import { JobOccurrenceStatus, type JobStatusUpdateMessage, type WorkerDiscoveryRequest, type WorkerHeartbeatMessage, type WorkerLogBatchMessage } from '../protocol.ts';
import type { TransportHooks, WorkerTransport } from '../transport.ts';
import {
  GatewaySettlement,
  isTransient,
  sleep,
  WorkerGatewayClient,
  WorkerGatewayError,
  type GatewayJob,
  type GatewaySettleRequest,
} from './gateway-client.ts';

const MaxJobsPerRequest = 20;
const MaxLogsPerRequest = 1000;
const MaxRenewalsPerRequest = 500;
const MaxCancellationIds = 1000;
const CancellationWaitSeconds = 20;
const ErrorDelayMs = 5000;
const MinimumPollMs = 1000;
const RenewalStepMs = 250;

/** Source reported to the processor for gateway deliveries. */
export const GatewaySource = { queue: 'worker-gateway' };

/** A job leased from the gateway and its settlement state. */
interface HeldJob {
  readonly job: GatewayJob;
  /** Lower-cased job type, when the body could be read. */
  readonly jobType: string | undefined;
  /** The gateway has been told the outcome, or the lease is gone: nothing renews or settles it any more. */
  settled: boolean;
}

/**
 * HTTP: the API's worker gateway, for PostgreSQL-only deployments. No broker and no Redis.
 *
 * Jobs are leased with long polls, only for the instance's free slots and without the types at their own
 * limit. Leases are renewed every third of their lifetime while jobs run; a worker that dies stops renewing
 * and the API delivers its jobs again. A retry waits in the API, so a failed job holds no slot meanwhile.
 * Cancellations are long-polled from the gateway too.
 */
export class HttpTransport implements WorkerTransport {
  readonly output: JobOutput;
  readonly client: WorkerGatewayClient;
  private readonly options: ResolvedWorkerOptions;
  private readonly jobs: ReadonlyMap<string, RegisteredJob>;
  private readonly cancellations: CancellationRegistry;
  private readonly hooks: TransportHooks;
  private readonly logger: Logger;
  private readonly held = new Map<number, HeldJob>();
  private readonly runningByType = new Map<string, number>();
  /** Aborted by `stopConsuming`: ends the lease loop. */
  private readonly leasing = new AbortController();
  /** Aborted by `close`: ends renewals and cancellation polls, which running jobs need until then. */
  private readonly lifetime = new AbortController();
  private loops: Promise<void>[] = [];
  private slotFreed: (() => void) | null = null;
  private running = 0;
  private leaseSeconds = 60;
  private closed = false;

  constructor(options: ResolvedWorkerOptions, jobs: ReadonlyMap<string, RegisteredJob>, cancellations: CancellationRegistry, hooks: TransportHooks) {
    if (!options.http)
      throw new Error('HTTP options are missing.');

    this.options = options;
    this.jobs = jobs;
    this.cancellations = cancellations;
    this.hooks = hooks;
    this.logger = options.logger;
    this.client = new WorkerGatewayClient(options.http, options.workerId, options.logger, options.instanceId);
    this.output = {
      retryDelay: 'broker',
      publishStatus: message => this.publishStatus(message),
      publishRetry: request => this.publishRetry(request),
      publishDeadLetter: request => this.publishDeadLetter(request),
    };
  }

  publishRegistration(message: WorkerDiscoveryRequest): Promise<void> {
    return this.client.register(message);
  }

  publishHeartbeat(message: WorkerHeartbeatMessage): Promise<void> {
    return this.client.heartbeat(message);
  }

  async publishLogs(batch: WorkerLogBatchMessage): Promise<void> {
    for (let start = 0; start < batch.logs.length; start += MaxLogsPerRequest) {
      const logs = batch.logs.slice(start, start + MaxLogsPerRequest);

      await this.client.logs({ logs, batchTimestamp: batch.batchTimestamp, count: logs.length });
    }
  }

  /** Checks the gateway and registers, retrying until `startupTimeoutSeconds`, then starts leasing. */
  async connect(): Promise<void> {
    const deadline = Date.now() + this.options.startupTimeoutSeconds * 1000;

    await this.untilDeadline('reach the worker gateway', deadline, () => this.client.ping(this.lifetime.signal));

    // Registered before leasing: the gateway hands out jobs only to registered workers.
    await this.untilDeadline('register with the worker gateway', deadline, () => this.hooks.onReady());

    this.loops = [this.leaseLoop(), this.renewLoop(), this.cancellationLoop()];

    this.logger.info(`Leasing jobs of ${this.options.workerId} from ${this.options.http!.baseUrl} over HTTP.`);
  }

  async stopConsuming(): Promise<void> {
    this.leasing.abort();
    this.wakeLeaseLoop();
  }

  async close(): Promise<void> {
    if (this.closed)
      return;

    this.closed = true;
    this.leasing.abort();
    this.lifetime.abort();
    this.wakeLeaseLoop();

    await Promise.allSettled(this.loops);
  }

  /** Runs `action` until it succeeds or `deadline` passes. Refused keys and requests fail at once. */
  private async untilDeadline(what: string, deadline: number, action: () => Promise<void>): Promise<void> {
    for (;;) {
      try {
        await action();
        return;
      } catch (error) {
        if (!isTransient(error) || Date.now() + 1000 >= deadline)
          throw new Error(`Could not ${what}: ${(error as Error).message}`, { cause: error });

        this.logger.warn(`Could not ${what} (${(error as Error).message}). Trying again...`);
        await sleep(Math.min(ErrorDelayMs, Math.max(0, deadline - Date.now() - 1000)), this.lifetime.signal);
      }
    }
  }

  // ---- Leasing ----

  private async leaseLoop(): Promise<void> {
    const signal = this.leasing.signal;

    while (!signal.aborted) {
      const free = this.options.maxParallelJobs - this.running;

      if (free <= 0) {
        await new Promise<void>(resolve => { this.slotFreed = resolve; });
        continue;
      }

      const started = Date.now();

      try {
        const response = await this.client.lease(Math.min(free, MaxJobsPerRequest), this.fullJobTypes(), signal);

        if (response.leaseSeconds > 0)
          this.leaseSeconds = response.leaseSeconds;

        for (const job of response.jobs)
          this.start(job);

        // The API answers at once while it shuts down.
        if (response.jobs.length === 0 && Date.now() - started < MinimumPollMs)
          await sleep(MinimumPollMs, signal);
      } catch (error) {
        if (signal.aborted)
          break;

        this.logger.warn(`Could not lease jobs: ${(error as Error).message}. Trying again in ${ErrorDelayMs / 1000}s.`);

        // 403: the API does not know this worker (any more), e.g. after its data was reset.
        if (error instanceof WorkerGatewayError && error.status === 403)
          await this.hooks.onReady().catch(e => this.logger.debug(`Registering again failed: ${(e as Error).message}`));

        await sleep(ErrorDelayMs, signal).catch(() => undefined);
      }
    }
  }

  private wakeLeaseLoop(): void {
    const wake = this.slotFreed;

    this.slotFreed = null;
    wake?.();
  }

  /** Job types whose own limit is reached on this instance; the gateway leaves them out. */
  private fullJobTypes(): string[] {
    return [...this.jobs.values()]
      .filter(job => (this.runningByType.get(job.name.toLowerCase()) ?? 0) >= job.options.maxParallelJobs)
      .map(job => job.name);
  }

  private start(job: GatewayJob): void {
    const running = this.held.get(job.id);

    // A lease that expired while its job still runs here (the API or its database was away for longer than a lease) is
    // handed out again, usually to this same instance. Starting it beside the running attempt ran the body twice at
    // once. The running attempt takes over the new lease instead, renews it and settles with it. Its slot was never
    // taken: `running` is counted only below.
    if (running && !running.settled) {
      running.job.leaseId = job.leaseId;
      this.logger.warn(`Job message ${job.id} (occurrence ${job.occurrenceId}) was delivered again while it still runs here. Keeping the running attempt under the new lease.`);
      return;
    }

    const parsed = parseJob(Buffer.from(job.body ?? '', 'utf8'));
    const held: HeldJob = { job, jobType: parsed?.jobNameInWorker.toLowerCase(), settled: false };
    const registered = held.jobType ? this.jobs.get(held.jobType) : undefined;

    this.held.set(job.id, held);
    this.running++;

    if (this.leasing.signal.aborted || (registered && (this.runningByType.get(held.jobType!) ?? 0) >= registered.options.maxParallelJobs)) {
      // Stopping, or more jobs of one type arrived in one answer than may run. The next request leaves the type out.
      void this.settle(held, { settlement: GatewaySettlement.Requeue }).finally(() => this.finished(held, false));
      return;
    }

    if (registered)
      this.runningByType.set(held.jobType!, (this.runningByType.get(held.jobType!) ?? 0) + 1);

    void this.hooks.handle(this.delivery(held), GatewaySource)
      .catch(error => this.logger.error(`Job message ${job.id} failed.`, error))
      .finally(() => this.finished(held, !!registered));
  }

  private finished(held: HeldJob, countedByType: boolean): void {
    if (this.held.get(held.job.id) === held)
      this.held.delete(held.job.id);

    if (countedByType && held.jobType)
      this.runningByType.set(held.jobType, Math.max(0, (this.runningByType.get(held.jobType) ?? 1) - 1));

    this.running--;
    this.wakeLeaseLoop();
  }

  private delivery(held: HeldJob): Delivery & { held: HeldJob } {
    const { job } = held;

    return {
      held,
      body: Buffer.from(job.body ?? '', 'utf8'),
      headers: { OccurrenceId: job.occurrenceId, 'x-retry-count': job.retryCount ?? 0 },
      correlationId: job.occurrenceId,
      redelivered: !!job.redelivered,
      ack: () => this.settle(held, { settlement: GatewaySettlement.Ack }),
      nack: (requeue: boolean, reason?: string) => this.settle(held, requeue
        ? { settlement: GatewaySettlement.Requeue }
        : { settlement: GatewaySettlement.DeadLetter, retryCount: job.retryCount ?? 0, maxRetries: 0, exception: reason ?? 'The worker rejected the message.', status: JobOccurrenceStatus.Failed }),
    };
  }

  // ---- Settlement ----

  /**
   * Tells the gateway the outcome once. Not cancelled by shutdown: the outcome has to reach the API.
   * Never throws: a lost lease (409) or an unreachable API means the job is delivered again.
   */
  private async settle(held: HeldJob, request: GatewaySettleRequest): Promise<void> {
    if (held.settled)
      return;

    held.settled = true;

    try {
      if (!await this.client.settle(held.job, request))
        this.logger.warn(`Job message ${held.job.id} was settled after its lease had been lost. The API delivers it again.`);
    } catch (error) {
      this.logger.error(`Could not settle job message ${held.job.id} (settlement ${request.settlement}). The API delivers it again when its lease expires.`, error);
    }
  }

  private publishStatus(message: JobStatusUpdateMessage): Promise<void> {
    return this.client.status(message);
  }

  /** The gateway holds the retry until it is due. */
  private publishRetry({ delivery, retryCount, maxRetries, notBefore }: RetryRequest): Promise<void> {
    const held = (delivery as Partial<ReturnType<HttpTransport['delivery']>>).held;

    if (!held)
      throw new Error('The delivery did not come from the worker gateway.');

    return this.settle(held, {
      settlement: GatewaySettlement.Retry,
      retryCount,
      maxRetries,
      delaySeconds: Math.max(0, Math.round((notBefore - Date.now()) / 1000)),
    });
  }

  /** The API keeps the job data it has, with its secret references, so only the failure is sent. */
  private async publishDeadLetter({ message, occurrenceId, retryCount, maxRetries }: DeadLetterRequest): Promise<void> {
    const id = occurrenceId.toLowerCase();
    const held = [...this.held.values()].find(h => !h.settled && h.job.occurrenceId?.toLowerCase() === id);

    if (!held) {
      this.logger.warn(`Job ${message.id} could not be dead-lettered: it is not leased any more (occurrence ${occurrenceId}).`);
      return;
    }

    await this.settle(held, {
      settlement: GatewaySettlement.DeadLetter,
      retryCount,
      maxRetries,
      exception: message.exception,
      status: message.status,
    });
  }

  // ---- Renewals ----

  private async renewLoop(): Promise<void> {
    const signal = this.lifetime.signal;
    let lastRenewal = Date.now();

    try {
      for (;;) {
        // Short steps: the lease time is only known from the first answer on and may be shorter than assumed.
        await sleep(RenewalStepMs, signal);

        const held = [...this.held.values()].filter(h => !h.settled);

        if (held.length === 0) {
          lastRenewal = Date.now();
          continue;
        }

        if (Date.now() - lastRenewal < this.leaseSeconds * 1000 / 3)
          continue;

        lastRenewal = Date.now();

        for (let start = 0; start < held.length; start += MaxRenewalsPerRequest) {
          // The lease ids as sent: a job delivered again meanwhile runs under a new lease that this answer does not cover.
          const chunk = held.slice(start, start + MaxRenewalsPerRequest).map(h => ({ held: h, leaseId: h.job.leaseId }));

          try {
            const { renewed, lost } = await this.client.renew(chunk.map(c => ({ id: c.held.job.id, leaseId: c.leaseId })), signal);

            if (lost.length > 0)
              this.leasesLost(chunk, new Set(lost));
            else if (renewed < chunk.filter(c => !c.held.settled && this.held.has(c.held.job.id)).length)
              this.logger.warn('Lost the lease of a running job. The API delivers it again.');
          } catch (error) {
            if (signal.aborted)
              throw error;

            if (error instanceof WorkerGatewayError && error.status === 409)
              this.logger.warn('Lost the lease of a running job. The API delivers it again.');
            else
              this.logger.warn(`Could not renew leases: ${(error as Error).message}`);
          }
        }
      }
    } catch {
      // Closed.
    }
  }

  /**
   * Another instance took over these leases (the API fences them by holder). The runs here stop the way a cancellation
   * does, but report nothing and settle nothing: the API refuses both, and the new holder reports the job.
   */
  private leasesLost(chunk: Array<{ held: HeldJob; leaseId: string }>, lost: Set<number>): void {
    for (const { held, leaseId } of chunk) {
      if (!lost.has(held.job.id) || held.settled || this.held.get(held.job.id) !== held || held.job.leaseId !== leaseId)
        continue;

      held.settled = true;
      this.logger.warn(`Lost the lease of job message ${held.job.id} (occurrence ${held.job.occurrenceId}) to another instance. Cancelling its run.`);
      this.cancellations.abort(held.job.occurrenceId, 'leaseLost', 'Another worker instance took over the lease of this job.');
    }
  }

  // ---- Cancellations ----

  private async cancellationLoop(): Promise<void> {
    const signal = this.lifetime.signal;

    while (!signal.aborted) {
      const started = Date.now();

      try {
        const running = this.cancellations.runningIds().slice(0, MaxCancellationIds);
        let stopped = 0;

        for (const occurrenceId of await this.client.cancellations(running, CancellationWaitSeconds, signal)) {
          if (this.cancellations.cancel(occurrenceId)) {
            stopped++;
            this.logger.info(`Cancelling occurrence ${occurrenceId}.`);
          }
        }

        if (stopped === 0 && Date.now() - started < MinimumPollMs)
          await sleep(MinimumPollMs, signal);
      } catch (error) {
        if (signal.aborted)
          break;

        this.logger.warn(`Could not ask for cancellations: ${(error as Error).message}. Trying again in ${ErrorDelayMs / 1000}s.`);
        await sleep(ErrorDelayMs, signal).catch(() => undefined);
      }
    }
  }
}
