import type { DurableEvent, DurableRuntime, WaitForEventOptions } from './durable.ts';
import { JobAbortedError, PermanentJobError } from './errors.ts';
import type { LogLevel, OccurrenceLog, ScheduledJobMessage } from './protocol.ts';

/** What a job handler receives. */
export interface JobContext<TData = unknown> {
  /** Id of this execution. Stable across retries and redeliveries, so it works as an idempotency key. */
  readonly occurrenceId: string;
  readonly jobId: string;
  readonly jobName: string;
  /** The scheduled job as sent by the API. */
  readonly job: ScheduledJobMessage;
  /** Parsed job data, or `undefined` when the job has none. Invalid JSON fails the job permanently. */
  readonly data: TData;
  /** Job data as the raw JSON string. */
  readonly rawData: string | null;
  /** 0 on the first attempt, then 1, 2, ... on retries. */
  readonly retryCount: number;
  /** Instance id of this worker process. */
  readonly instanceId: string;
  /**
   * Aborted when the job is cancelled from the dashboard, times out, or the worker shuts down.
   * Pass it to fetch/streams and check it in loops; `signal.reason` is a `JobAbortedError`.
   */
  readonly signal: AbortSignal;
  /** Throws the abort reason if the job has been aborted. */
  throwIfAborted(): void;

  /** Writes an Information log to the occurrence. */
  log(message: string, data?: Record<string, unknown>): void;
  debug(message: string, data?: Record<string, unknown>): void;
  warn(message: string, data?: Record<string, unknown>): void;
  error(message: string, error?: unknown, data?: Record<string, unknown>): void;

  /**
   * 0 on the first run of the occurrence, then 1, 2, ... each time a suspended occurrence is resumed.
   */
  readonly resume: number;

  /**
   * Durable step: runs `fn` once and records its result (as JSON). When the occurrence is resumed, the code runs again
   * from the start and the step returns the recorded result without running `fn`. The result is returned as it reads
   * back from JSON on every run, the first included.
   */
  step<T>(name: string, fn: () => T | Promise<T>): Promise<T>;

  /**
   * Durable sleep. Up to 10 seconds it waits in the worker; a longer sleep suspends the occurrence and frees the worker
   * until the time is reached. Do not catch the `JobSuspendedError` it throws.
   */
  sleep(ms: number): Promise<void>;

  /**
   * Suspends the occurrence until the event `name` arrives (`POST /workflows/events`) or `timeoutMs` passes. Returns
   * whether it arrived and its payload. Do not catch the `JobSuspendedError` it throws.
   */
  waitForEvent<TPayload = unknown>(name: string, options: WaitForEventOptions): Promise<DurableEvent<TPayload>>;
}

export type LogSink = (log: OccurrenceLog) => void;

export function createJobContext<TData>(args: {
  occurrenceId: string;
  job: ScheduledJobMessage;
  retryCount: number;
  instanceId: string;
  signal: AbortSignal;
  sink: LogSink;
  /** The durable calls of this run. Without it the durable methods are not supported. */
  durable?: DurableRuntime;
}): JobContext<TData> {
  const { job, signal, sink } = args;
  let parsed = false;
  let data: TData;

  const write = (level: LogLevel, message: string, extra?: Record<string, unknown> | null, category = 'UserCode', exceptionType?: string) =>
    sink({
      timestamp: new Date().toISOString(),
      level,
      message,
      data: extra ?? null,
      category,
      exceptionType: exceptionType ?? null,
    });

  const durable = () => {
    if (!args.durable)
      throw new Error('Durable calls are supported only when the job runs in a Milvaion worker.');

    return args.durable;
  };

  return {
    occurrenceId: args.occurrenceId,
    resume: args.durable?.resume ?? 0,
    step: async (name, fn) => durable().step(name, fn),
    sleep: async ms => durable().sleep(ms),
    waitForEvent: async (name, options) => durable().waitForEvent(name, options),
    jobId: job.id,
    jobName: job.jobNameInWorker,
    job,
    rawData: job.jobData ?? null,
    retryCount: args.retryCount,
    instanceId: args.instanceId,
    signal,

    get data(): TData {
      if (!parsed) {
        data = parseJobData<TData>(job.jobData);
        parsed = true;
      }

      return data;
    },

    throwIfAborted() {
      if (signal.aborted)
        throw signal.reason instanceof Error ? signal.reason : new JobAbortedError('cancelled', 'Job was aborted.');
    },

    log: (message, extra) => write('Information', message, extra),
    debug: (message, extra) => write('Debug', message, extra),
    warn: (message, extra) => write('Warning', message, extra),

    error(message, error, extra) {
      const details: Record<string, unknown> = { ...extra };
      let exceptionType: string | undefined;

      if (error instanceof Error) {
        exceptionType = error.name;
        details.ExceptionType = error.name;
        details.StackTrace = error.stack;
        details.InnerException = error.cause instanceof Error ? error.cause.message : error.cause === undefined ? null : String(error.cause);
      } else if (error !== undefined) {
        details.Error = String(error);
      }

      write('Error', message, details, 'UserDefined', exceptionType);
    },
  };
}

function parseJobData<TData>(jobData: string | null | undefined): TData {
  if (jobData === null || jobData === undefined || jobData.trim() === '')
    return undefined as TData;

  try {
    return JSON.parse(jobData) as TData;
  } catch (error) {
    throw new PermanentJobError('Job data is not valid JSON.', { cause: error });
  }
}
