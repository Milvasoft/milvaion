/**
 * Durable execution: job code that sleeps for hours or waits for an event without holding a worker.
 * See docs/githubdocs/WORKER-PROTOCOL.md, "Durable execution".
 */
import { PermanentJobError } from './errors.ts';

/** The durable protocol version this SDK speaks. A resumed occurrence of a later version fails permanently. */
export const DurableProtocolVersion = 1;

/** The longest result one step may record, as JSON text. */
export const DurableMaxResultLength = 256 * 1024;

/** The most durable calls one occurrence may make. */
export const DurableMaxCheckpoints = 1000;

/** Sleeps up to this long wait in the worker; longer ones suspend the occurrence. */
export const DurableInlineSleepLimitMs = 10_000;

/** What a durable call recorded: `0` step, `1` sleep, `2` event wait. */
export const DurableCheckpointKind = {
  Step: 0,
  Sleep: 1,
  Event: 2,
} as const;

export type DurableCheckpointKind = (typeof DurableCheckpointKind)[keyof typeof DurableCheckpointKind];

/** One durable call of an occurrence, as it goes over the wire. Times are ISO-8601 UTC. */
export interface DurableCheckpoint {
  seq: number;
  kind: DurableCheckpointKind;
  name: string;
  /** A step's result or an event's payload, as JSON text. */
  result?: string | null;
  until?: string | null;
  correlation?: string | null;
  done: boolean;
  timedOut: boolean;
  createdAt: string;
  doneAt?: string | null;
}

/** The `durable` property of a resumed job body. */
export interface DurableJobState {
  version: number;
  resume: number;
  checkpoints: DurableCheckpoint[];
}

/** The `durable` property of a status update. */
export interface DurableReport {
  version: number;
  checkpoints: DurableCheckpoint[];
  suspendUntil?: string;
  waitSeq?: number;
  /** The job body as received, without its `durable` property. */
  job?: Record<string, unknown>;
}

/** What `ctx.waitForEvent` returns. */
export interface DurableEvent<TPayload = unknown> {
  name: string;
  /** False when the wait timed out. */
  received: boolean;
  /** The payload the event carried, as JSON text; null when it timed out or carried none. */
  payload: string | null;
  /** The payload parsed from JSON; undefined when there is none. */
  readonly data: TPayload | undefined;
}

export interface WaitForEventOptions {
  /** How long to wait before giving up. Must be positive. */
  timeoutMs: number;
  /** Only an event with this correlation counts. Omitted: any correlation. At most 200 characters. */
  correlation?: string | null;
}

/**
 * Thrown by a durable call that has to wait: the occurrence is suspended and resumed later. Do not catch it; if the
 * code does anyway, every later durable call throws it again and the run still ends as suspended.
 */
export class JobSuspendedError extends Error {
  readonly until: Date;

  constructor(until: Date, message: string) {
    super(message);
    this.name = 'JobSuspendedError';
    this.until = until;
  }
}

/** The code took another path on replay than on the run that recorded the checkpoints. Fails the occurrence permanently. */
export class NonDeterministicReplayError extends PermanentJobError {
  constructor(message: string) {
    super(message);
    this.name = 'NonDeterministicReplayError';
  }
}

/** Reads a property case-insensitively, as everywhere in the job body. */
function prop(source: unknown, name: string): unknown {
  if (!source || typeof source !== 'object' || Array.isArray(source))
    return undefined;

  const lower = name.toLowerCase();

  for (const [key, value] of Object.entries(source))
    if (key.toLowerCase() === lower)
      return value;

  return undefined;
}

function num(value: unknown, fallback: number): number {
  return typeof value === 'number' && Number.isFinite(value) ? Math.trunc(value) : fallback;
}

function str(value: unknown): string | null {
  return typeof value === 'string' ? value : null;
}

/** The durable state of a job body, or undefined on the first run (no `durable` property). */
export function parseDurableState(job: unknown): DurableJobState | undefined {
  const durable = prop(job, 'durable');

  if (!durable || typeof durable !== 'object')
    return undefined;

  const checkpoints = prop(durable, 'checkpoints');

  return {
    version: num(prop(durable, 'version'), DurableProtocolVersion),
    resume: num(prop(durable, 'resume'), 0),
    checkpoints: Array.isArray(checkpoints) ? checkpoints.map(parseCheckpoint) : [],
  };
}

function parseCheckpoint(raw: unknown): DurableCheckpoint {
  return {
    seq: num(prop(raw, 'seq'), -1),
    kind: num(prop(raw, 'kind'), 0) as DurableCheckpointKind,
    name: str(prop(raw, 'name')) ?? '',
    result: str(prop(raw, 'result')),
    until: str(prop(raw, 'until')),
    correlation: str(prop(raw, 'correlation')),
    done: prop(raw, 'done') === true,
    timedOut: prop(raw, 'timedOut') === true,
    createdAt: str(prop(raw, 'createdAt')) ?? new Date(0).toISOString(),
    doneAt: str(prop(raw, 'doneAt')),
  };
}

/** The job body as received, without its `durable` property: the API puts the current one in when it resumes. */
export function durableJobBody(body: Buffer | string): Record<string, unknown> | undefined {
  try {
    const job = JSON.parse(typeof body === 'string' ? body : body.toString('utf8'));

    if (!job || typeof job !== 'object' || Array.isArray(job))
      return undefined;

    for (const key of Object.keys(job))
      if (key.toLowerCase() === 'durable')
        delete job[key];

    return job;
  } catch {
    return undefined;
  }
}

function makeEvent<T>(name: string, received: boolean, payload: string | null): DurableEvent<T> {
  return {
    name,
    received,
    payload,
    get data(): T | undefined {
      return payload === null || payload === '' ? undefined : JSON.parse(payload) as T;
    },
  };
}

/** Strips the absent optional fields, so the wire message has the shape of the .NET SDK's. */
function clean(checkpoint: DurableCheckpoint): DurableCheckpoint {
  const copy = { ...checkpoint };

  for (const key of ['result', 'until', 'correlation', 'doneAt'] as const)
    if (copy[key] === null || copy[key] === undefined)
      delete copy[key];

  return copy;
}

export interface DurableRuntimeOptions {
  /** Reports a finished checkpoint to the API right away, so a crash does not lose it. */
  publish?: (checkpoint: DurableCheckpoint) => Promise<void>;
  /** The current time; for tests. */
  clock?: () => Date;
  /** Waits in the worker for a short sleep. */
  sleep?: (ms: number, signal: AbortSignal) => Promise<void>;
  /** Aborts a short sleep. */
  signal?: AbortSignal;
}

/**
 * The durable calls of one run of an occurrence: replays what earlier runs recorded, records what this run does, and
 * suspends the occurrence when it has to wait.
 */
export class DurableRuntime {
  /** The `resume` of this run: 0 for the first. */
  readonly resume: number;
  private readonly history = new Map<number, DurableCheckpoint>();
  private readonly recorded: DurableCheckpoint[] = [];
  private readonly options: DurableRuntimeOptions;
  private next = 0;
  private busy = false;
  private suspendedAt: { until: Date; waitSeq?: number } | undefined;

  /** Throws a `PermanentJobError` when the state is of a later protocol version. */
  constructor(state: DurableJobState | undefined, options: DurableRuntimeOptions = {}) {
    if (state && state.version > DurableProtocolVersion)
      throw new PermanentJobError(`The occurrence was suspended with durable protocol version ${state.version}, and this worker speaks version ${DurableProtocolVersion}. Upgrade the worker SDK.`);

    for (const checkpoint of state?.checkpoints ?? [])
      this.history.set(checkpoint.seq, checkpoint);

    this.resume = state?.resume ?? 0;
    this.options = options;
  }

  /** Set once the code has to wait. */
  get suspension(): { until: Date; waitSeq?: number } | undefined {
    return this.suspendedAt;
  }

  /** The checkpoints this run recorded or finished. */
  get checkpoints(): readonly DurableCheckpoint[] {
    return this.recorded;
  }

  /** The `durable` property of the Suspended status, or undefined if the run did not suspend. */
  buildReport(): DurableReport | undefined {
    if (!this.suspendedAt)
      return undefined;

    return {
      version: DurableProtocolVersion,
      checkpoints: this.recorded.map(clean),
      suspendUntil: this.suspendedAt.until.toISOString(),
      ...(this.suspendedAt.waitSeq !== undefined ? { waitSeq: this.suspendedAt.waitSeq } : {}),
    };
  }

  async step<T>(name: string, fn: () => T | Promise<T>): Promise<T> {
    if (typeof fn !== 'function')
      throw new TypeError('A durable step needs a function.');

    validateName(name, 'step');

    return this.enter(async () => {
      const seq = this.next;
      const recorded = this.history.get(seq);

      if (recorded?.done) {
        match(recorded, DurableCheckpointKind.Step, name, seq);
        this.next++;

        return readResult<T>(recorded.result, name, seq);
      }

      if (recorded)
        match(recorded, DurableCheckpointKind.Step, name, seq);

      checkRoom(seq);

      const startedAt = this.now();
      const value = await fn();
      const json = value === undefined ? undefined : JSON.stringify(value);

      if (json !== undefined && json.length > DurableMaxResultLength)
        throw new PermanentJobError(`The result of step '${name}' is ${json.length} characters as JSON; a step may record at most ${DurableMaxResultLength}. Store large data elsewhere (files, the key/value store) and return a reference.`);

      this.next++;

      await this.record({
        seq,
        kind: DurableCheckpointKind.Step,
        name,
        result: json ?? null,
        done: true,
        timedOut: false,
        createdAt: startedAt.toISOString(),
        doneAt: this.now().toISOString(),
      }, true);

      // The first run returns what a replay returns.
      return readResult<T>(json ?? null, name, seq);
    });
  }

  async sleep(ms: number): Promise<void> {
    if (typeof ms !== 'number' || Number.isNaN(ms) || ms < 0)
      throw new RangeError('A sleep cannot be negative.');

    return this.enter(async () => {
      const seq = this.next;
      const now = this.now();
      const recorded = this.history.get(seq);

      if (recorded) {
        match(recorded, DurableCheckpointKind.Sleep, 'sleep', seq);

        const until = recorded.until ? new Date(recorded.until) : now;

        if (recorded.done || until.getTime() <= now.getTime()) {
          this.next++;

          if (!recorded.done)
            await this.record(finished(recorded, now), true);

          return;
        }

        // Sent again before the timer was due, for example after a crash: wait for the rest of it.
        this.suspend(until, undefined, `Sleeping until ${until.toISOString()}.`);
      }

      checkRoom(seq);

      const until = new Date(now.getTime() + ms);

      if (ms <= DurableInlineSleepLimitMs) {
        const wait = this.options.sleep ?? delay;

        await wait(ms, this.options.signal ?? new AbortController().signal);

        this.next++;

        await this.record({
          seq, kind: DurableCheckpointKind.Sleep, name: 'sleep', until: until.toISOString(), done: true, timedOut: false,
          createdAt: now.toISOString(), doneAt: this.now().toISOString(),
        }, true);

        return;
      }

      await this.record({
        seq, kind: DurableCheckpointKind.Sleep, name: 'sleep', until: until.toISOString(), done: false, timedOut: false, createdAt: now.toISOString(),
      }, false);

      this.suspend(until, undefined, `Sleeping until ${until.toISOString()}.`);
    });
  }

  async waitForEvent<T = unknown>(name: string, options: WaitForEventOptions): Promise<DurableEvent<T>> {
    validateName(name, 'event');

    const timeoutMs = options?.timeoutMs;

    if (typeof timeoutMs !== 'number' || Number.isNaN(timeoutMs) || timeoutMs <= 0)
      throw new RangeError('The timeout must be positive.');

    const correlation = options.correlation ?? null;

    if (correlation !== null && correlation.length > 200)
      throw new RangeError('A correlation is at most 200 characters.');

    return this.enter(async () => {
      const seq = this.next;
      const now = this.now();
      const recorded = this.history.get(seq);

      if (recorded) {
        match(recorded, DurableCheckpointKind.Event, name, seq);

        if (recorded.done) {
          this.next++;

          return makeEvent<T>(name, !recorded.timedOut, recorded.timedOut ? null : recorded.result ?? null);
        }

        const until = recorded.until ? new Date(recorded.until) : now;

        if (until.getTime() <= now.getTime()) {
          this.next++;

          await this.record({ ...finished(recorded, now), timedOut: true }, true);

          return makeEvent<T>(name, false, null);
        }

        this.suspend(until, seq, `Waiting for event '${name}' until ${until.toISOString()}.`);
      }

      checkRoom(seq);

      const until = new Date(now.getTime() + timeoutMs);

      await this.record({
        seq, kind: DurableCheckpointKind.Event, name, correlation, until: until.toISOString(), done: false, timedOut: false, createdAt: now.toISOString(),
      }, false);

      this.suspend(until, seq, `Waiting for event '${name}' until ${until.toISOString()}.`);
    });
  }

  private now(): Date {
    return this.options.clock?.() ?? new Date();
  }

  private async record(checkpoint: DurableCheckpoint, publish: boolean): Promise<void> {
    this.history.set(checkpoint.seq, checkpoint);
    this.recorded.push(checkpoint);

    if (publish && this.options.publish)
      await this.options.publish(clean(checkpoint));
  }

  private suspend(until: Date, waitSeq: number | undefined, reason: string): never {
    this.suspendedAt = { until, waitSeq };

    throw new JobSuspendedError(until, reason);
  }

  /**
   * Durable calls run one at a time, and none after the run suspended: code that swallowed the suspension is told again.
   */
  private async enter<T>(body: () => Promise<T>): Promise<T> {
    if (this.suspendedAt)
      throw new JobSuspendedError(this.suspendedAt.until, 'The occurrence is suspended; durable calls are not possible until it is resumed.');

    if (this.busy)
      throw new Error('Durable calls must not run in parallel: await each one before the next, so every replay makes them in the same order.');

    this.busy = true;

    try {
      return await body();
    } finally {
      this.busy = false;
    }
  }
}

function readResult<T>(result: string | null | undefined, name: string, seq: number): T {
  if (result === null || result === undefined || result === '')
    return undefined as T;

  try {
    return JSON.parse(result) as T;
  } catch (error) {
    throw new NonDeterministicReplayError(`The recorded result of step '${name}' (position ${seq}) cannot be read: ${error instanceof Error ? error.message : String(error)}`);
  }
}

function finished(checkpoint: DurableCheckpoint, now: Date): DurableCheckpoint {
  return { ...checkpoint, done: true, doneAt: now.toISOString() };
}

function checkRoom(seq: number): void {
  if (seq >= DurableMaxCheckpoints)
    throw new PermanentJobError(`An occurrence may make at most ${DurableMaxCheckpoints} durable calls. Split the work into several jobs or workflow steps.`);
}

function validateName(name: unknown, what: string): void {
  if (typeof name !== 'string' || name.trim() === '')
    throw new TypeError(`A durable ${what} needs a name.`);

  if (name.length > 100)
    throw new RangeError(`A durable ${what} name is at most 100 characters.`);
}

function match(recorded: DurableCheckpoint, kind: DurableCheckpointKind, name: string, seq: number): void {
  if (recorded.kind === kind && recorded.name === name)
    return;

  throw new NonDeterministicReplayError(`Durable replay does not match at position ${seq}: the code called ${describe(kind, name)}, but the occurrence recorded ${describe(recorded.kind, recorded.name)} there. `
    + 'The code between durable calls must take the same path on every replay: read the clock, random numbers and outside data inside a step, and do not reorder, rename or remove steps of occurrences that are still suspended.');
}

function describe(kind: DurableCheckpointKind, name: string): string {
  switch (kind) {
    case DurableCheckpointKind.Step: return `step '${name}'`;
    case DurableCheckpointKind.Sleep: return 'a sleep';
    default: return `a wait for event '${name}'`;
  }
}

function delay(ms: number, signal: AbortSignal): Promise<void> {
  return new Promise((resolve, reject) => {
    if (signal.aborted)
      return reject(signal.reason);

    const timer = setTimeout(() => {
      signal.removeEventListener('abort', onAbort);
      resolve();
    }, ms);

    const onAbort = () => {
      clearTimeout(timer);
      reject(signal.reason);
    };

    signal.addEventListener('abort', onAbort, { once: true });
  });
}
