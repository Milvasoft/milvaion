import assert from 'node:assert/strict';
import { describe, it } from 'node:test';
import type { JobContext } from '../src/context.ts';
import { createJobContext } from '../src/context.ts';
import {
  DurableCheckpointKind as K,
  DurableRuntime,
  durableJobBody,
  JobSuspendedError,
  parseDurableState,
  type DurableCheckpoint,
  type DurableEvent,
  type DurableJobState,
} from '../src/durable.ts';
import { JobOccurrenceStatus as S } from '../src/protocol.ts';
import { delivery, JobId, OccurrenceId, setup, type FakePublisher } from './helpers.ts';

const Hour = 3_600_000;

/** The job of the .NET tests: a step, a long sleep, an event wait and another step. */
function orderJob() {
  const state = { chargeRuns: 0, shipRuns: 0, charged: undefined as number | undefined, approval: undefined as DurableEvent<{ approvedBy: string }> | undefined };

  const handler = async (ctx: JobContext) => {
    state.charged = await ctx.step('charge', () => {
      state.chargeRuns++;
      return 42;
    });

    await ctx.sleep(Hour);

    state.approval = await ctx.waitForEvent<{ approvedBy: string }>('order.approved', { timeoutMs: 24 * Hour, correlation: 'order-1' });

    await ctx.step('ship', () => {
      state.shipRuns++;
    });
  };

  return { state, handler };
}

function statusUpdates(publisher: FakePublisher): any[] {
  return publisher.to('job_status_updates_queue').map(m => m.body);
}

function suspended(publisher: FakePublisher): any {
  const update = statusUpdates(publisher).findLast(u => u.status === S.Suspended);

  assert.ok(update, 'the run suspended');
  return update;
}

/**
 * What the API does at `suspendUntil` or when the event arrives: merges the reported checkpoints into what it had,
 * closes the open one and sends the stored job body again with `durable`.
 */
function resumeFrom(previous: DurableJobState | undefined, update: any, eventPayload?: string | null): { state: DurableJobState; body: Record<string, unknown> } {
  const bySeq = new Map<number, DurableCheckpoint>();

  for (const checkpoint of previous?.checkpoints ?? [])
    bySeq.set(checkpoint.seq, checkpoint);

  for (const checkpoint of update.durable.checkpoints as DurableCheckpoint[])
    bySeq.set(checkpoint.seq, structuredClone(checkpoint));

  for (const checkpoint of bySeq.values()) {
    if (checkpoint.done)
      continue;

    checkpoint.done = true;
    checkpoint.doneAt = new Date().toISOString();

    if (checkpoint.kind === K.Event) {
      checkpoint.timedOut = eventPayload === null || eventPayload === undefined;
      checkpoint.result = eventPayload ?? null;
    }
  }

  const state: DurableJobState = { version: 1, resume: (previous?.resume ?? 0) + 1, checkpoints: [...bySeq.values()].sort((a, b) => a.seq - b.seq) };

  return { state, body: { ...update.durable.job, durable: state } };
}

describe('durable execution', () => {
  it('runs the step once on the first run and suspends at a long sleep', async () => {
    const { state, handler } = orderJob();
    const { processor, publisher, consumer } = setup({ TestJob: handler });
    const d = delivery({});

    await processor.handle(d, consumer);

    assert.deepEqual(d.settled, ['ack']);
    assert.equal(publisher.deadLettered().length, 0, 'a suspension is not dead-lettered');
    assert.equal(publisher.to(consumer.queue).length, 0, 'nor retried');
    assert.equal(state.chargeRuns, 1);
    assert.equal(processor.running, 0, 'the slot is free');

    const update = suspended(publisher);

    assert.equal(update.resume, 0);
    assert.equal(update.durable.version, 1);
    assert.ok(Math.abs(Date.parse(update.durable.suspendUntil) - (Date.now() + Hour)) < 60_000);
    assert.equal(update.durable.waitSeq, undefined);
    assert.equal(update.durable.checkpoints.length, 2);
    assert.deepEqual(
      update.durable.checkpoints.map((c: DurableCheckpoint) => [c.seq, c.kind, c.name, c.result, c.done]),
      [[0, K.Step, 'charge', '42', true], [1, K.Sleep, 'sleep', undefined, false]]);
  });

  it('reports a finished step at once with a Running status', async () => {
    const { handler } = orderJob();
    const { processor, publisher, consumer } = setup({ TestJob: handler });

    await processor.handle(delivery({}), consumer);

    const updates = statusUpdates(publisher);
    const report = updates.find(u => u.status === S.Running && u.durable);

    assert.ok(report);
    assert.ok(updates.indexOf(report) < updates.findIndex(u => u.status === S.Suspended));
    assert.equal(report.durable.checkpoints.length, 1);
    assert.equal(report.durable.checkpoints[0].name, 'charge');
    assert.equal(report.durable.checkpoints[0].done, true);
  });

  it('carries resume on every status update', async () => {
    const { handler } = orderJob();
    const first = setup({ TestJob: handler });

    await first.processor.handle(delivery({}, {}, true), first.consumer);

    assert.ok(statusUpdates(first.publisher).length >= 3);
    assert.ok(statusUpdates(first.publisher).every(u => u.resume === 0));

    const { body } = resumeFrom(undefined, suspended(first.publisher));
    const second = setup({ TestJob: handler });

    await second.processor.handle(delivery(body), second.consumer);

    assert.ok(statusUpdates(second.publisher).every(u => u.resume === 1));
  });

  it('replays finished steps on resume without running them, and suspends at the event wait', async () => {
    const { state, handler } = orderJob();
    const first = setup({ TestJob: handler });

    await first.processor.handle(delivery({}), first.consumer);

    const { body } = resumeFrom(undefined, suspended(first.publisher));
    const second = setup({ TestJob: handler });
    const d = delivery(body);

    await second.processor.handle(d, second.consumer);

    assert.deepEqual(d.settled, ['ack']);
    assert.equal(state.chargeRuns, 1, "the step's result is replayed, not run again");
    assert.equal(state.charged, 42);

    const update = suspended(second.publisher);

    assert.equal(update.resume, 1);
    assert.equal(update.durable.waitSeq, 2);

    const wait = update.durable.checkpoints.filter((c: DurableCheckpoint) => c.kind === K.Event);

    assert.equal(wait.length, 1);
    assert.equal(wait[0].name, 'order.approved');
    assert.equal(wait[0].correlation, 'order-1');
    assert.equal(wait[0].done, false);
  });

  it('resumes with the event and its payload, and finishes the job', async () => {
    const { state, handler } = orderJob();
    const first = setup({ TestJob: handler });

    await first.processor.handle(delivery({}), first.consumer);

    const r1 = resumeFrom(undefined, suspended(first.publisher));
    const second = setup({ TestJob: handler });

    await second.processor.handle(delivery(r1.body), second.consumer);

    const r2 = resumeFrom(r1.state, suspended(second.publisher), '{"approvedBy":"ayse"}');
    const third = setup({ TestJob: handler });

    await third.processor.handle(delivery(r2.body), third.consumer);

    assert.equal(third.publisher.statuses().at(-1), S.Completed);
    assert.equal(state.approval?.received, true);
    assert.equal(state.approval?.payload, '{"approvedBy":"ayse"}');
    assert.equal(state.approval?.data?.approvedBy, 'ayse');
    assert.equal(state.chargeRuns, 1);
    assert.equal(state.shipRuns, 1);
  });

  it('resumes without the event when the wait timed out', async () => {
    const { state, handler } = orderJob();
    const first = setup({ TestJob: handler });

    await first.processor.handle(delivery({}), first.consumer);

    const r1 = resumeFrom(undefined, suspended(first.publisher));
    const second = setup({ TestJob: handler });

    await second.processor.handle(delivery(r1.body), second.consumer);

    const r2 = resumeFrom(r1.state, suspended(second.publisher), null);
    const third = setup({ TestJob: handler });

    await third.processor.handle(delivery(r2.body), third.consumer);

    assert.equal(third.publisher.statuses().at(-1), S.Completed);
    assert.equal(state.approval?.received, false);
    assert.equal(state.approval?.payload, null);
    assert.equal(state.approval?.data, undefined);
  });

  it('times out a wait in the worker when its deadline passed and the API has not closed it', async () => {
    const { state, handler } = orderJob();
    const { processor, publisher, consumer } = setup({ TestJob: handler });
    const durable = {
      version: 1,
      resume: 2,
      checkpoints: [
        { seq: 0, kind: K.Step, name: 'charge', result: '42', done: true },
        { seq: 1, kind: K.Sleep, name: 'sleep', until: new Date(Date.now() - 2 * Hour).toISOString(), done: true },
        { seq: 2, kind: K.Event, name: 'order.approved', correlation: 'order-1', until: new Date(Date.now() - 1000).toISOString(), done: false },
      ],
    };

    await processor.handle(delivery({ durable }), consumer);

    assert.equal(publisher.statuses().at(-1), S.Completed);
    assert.equal(state.approval?.received, false);

    const timedOut = statusUpdates(publisher).find(u => u.durable?.checkpoints[0]?.seq === 2);

    assert.equal(timedOut.status, S.Running);
    assert.equal(timedOut.durable.checkpoints[0].timedOut, true);
    assert.equal(timedOut.durable.checkpoints[0].done, true);
  });

  it('does not run a step again after a crash that followed it', async () => {
    // The worker died after it reported the charge step; the occurrence is sent again with that checkpoint.
    const { state, handler } = orderJob();
    const { processor, publisher, consumer } = setup({ TestJob: handler });

    await processor.handle(delivery({ durable: { version: 1, resume: 1, checkpoints: [{ seq: 0, kind: K.Step, name: 'charge', result: '7', done: true }] } }), consumer);

    assert.equal(state.chargeRuns, 0);
    assert.equal(state.charged, 7);
    assert.equal(suspended(publisher).resume, 1);
  });

  it('reads the durable state case-insensitively', async () => {
    const { state, handler } = orderJob();
    const { processor, consumer } = setup({ TestJob: handler });

    await processor.handle(delivery({ Durable: { Version: 1, Resume: 1, Checkpoints: [{ Seq: 0, Kind: 0, Name: 'charge', Result: '9', Done: true }] } }), consumer);

    assert.equal(state.chargeRuns, 0);
    assert.equal(state.charged, 9);
  });

  it('fails permanently with a clear error when the code changed', async () => {
    const { handler } = orderJob();
    const { processor, publisher, consumer } = setup({ TestJob: handler });

    await processor.handle(delivery({ durable: { version: 1, resume: 1, checkpoints: [{ seq: 0, kind: K.Step, name: 'reserve', result: '1', done: true }] } }), consumer);

    const final = statusUpdates(publisher).at(-1);

    assert.equal(final.status, S.Failed);
    assert.ok(final.exception.startsWith('[PERMANENT FAILURE] '));
    assert.match(final.exception, /does not match at position 0/);
    assert.match(final.exception, /step 'charge'/);
    assert.match(final.exception, /step 'reserve'/);
    assert.equal(publisher.deadLettered().length, 1);
    assert.equal(publisher.to(consumer.queue).length, 0, 'not retried');
  });

  it('fails permanently when a recorded result cannot be read', async () => {
    const { processor, publisher, consumer } = setup({ TestJob: orderJob().handler });

    await processor.handle(delivery({ durable: { version: 1, resume: 1, checkpoints: [{ seq: 0, kind: K.Step, name: 'charge', result: '{not json', done: true }] } }), consumer);

    const final = statusUpdates(publisher).at(-1);

    assert.equal(final.status, S.Failed);
    assert.ok(final.exception.startsWith('[PERMANENT FAILURE] '));
  });

  it('fails permanently on a newer protocol version', async () => {
    const { processor, publisher, consumer } = setup({ TestJob: orderJob().handler });

    await processor.handle(delivery({ durable: { version: 2, resume: 1, checkpoints: [] } }), consumer);

    const final = statusUpdates(publisher).at(-1);

    assert.equal(final.status, S.Failed);
    assert.ok(final.exception.startsWith('[PERMANENT FAILURE] '));
    assert.match(final.exception, /Upgrade the worker SDK/);
    assert.equal(final.resume, 1);
  });

  it('still suspends when the code swallowed the suspension', async () => {
    let second: unknown;
    const { processor, publisher, consumer } = setup({
      TestJob: async ctx => {
        try {
          await ctx.sleep(5 * 60_000);
        } catch {
          // Wrong, but common.
        }

        try {
          await ctx.step('after', () => 1);
        } catch (error) {
          second = error;
        }
      },
    });

    await processor.handle(delivery({}), consumer);

    assert.ok(second instanceof JobSuspendedError, 'later durable calls suspend again');
    assert.ok(suspended(publisher).durable.suspendUntil);
    assert.equal(publisher.statuses().includes(S.Completed), false);
  });

  it('waits in the worker for a short sleep', async () => {
    const { processor, publisher, consumer, sleeps } = setup({ TestJob: async ctx => { await ctx.sleep(20); } });

    await processor.handle(delivery({}), consumer);

    assert.equal(publisher.statuses().at(-1), S.Completed);
    assert.deepEqual(sleeps, [20]);

    const report = statusUpdates(publisher).find(u => u.durable);

    assert.equal(report.status, S.Running);
    assert.equal(report.durable.checkpoints[0].kind, K.Sleep);
    assert.equal(report.durable.checkpoints[0].done, true);
  });

  it('refuses parallel durable calls', async () => {
    const { processor, publisher, consumer } = setup({
      TestJob: async ctx => {
        let open!: () => void;
        const gate = new Promise<void>(resolve => { open = resolve; });
        const first = ctx.step('a', async () => { await gate; return 1; });
        const second = ctx.step('b', () => 2);

        open();
        await Promise.all([first, second]);
      },
    }, { maxRetries: 0 });

    await processor.handle(delivery({}), consumer);

    const final = statusUpdates(publisher).at(-1);

    assert.equal(final.status, S.Failed);
    assert.match(final.exception, /must not run in parallel/);
  });

  it('replays a duplicate delivery of the same resume the same way', async () => {
    const { state, handler } = orderJob();
    const first = setup({ TestJob: handler });

    await first.processor.handle(delivery({}), first.consumer);

    const { body } = resumeFrom(undefined, suspended(first.publisher));
    const a = setup({ TestJob: handler });
    const b = setup({ TestJob: handler });

    await a.processor.handle(delivery(body), a.consumer);
    await b.processor.handle(delivery(body), b.consumer);

    assert.equal(suspended(a.publisher).durable.waitSeq, suspended(b.publisher).durable.waitSeq);
    assert.equal(state.chargeRuns, 1);
  });

  it('sends the job body back without its durable property', async () => {
    const { handler } = orderJob();
    const { processor, publisher, consumer } = setup({ TestJob: handler });

    await processor.handle(delivery({ jobData: '{"x":1}', Durable: { version: 1, resume: 1, checkpoints: [{ seq: 0, kind: 0, name: 'charge', result: '1', done: true }] } }), consumer);

    const job = suspended(publisher).durable.job;

    assert.equal(job.id, JobId);
    assert.equal(job.jobNameInWorker, 'TestJob');
    assert.equal(job.jobData, '{"x":1}');
    assert.equal('Durable' in job, false);
    assert.equal('durable' in job, false);
  });

  it('strips durable from a body case-insensitively', () => {
    const job = durableJobBody(Buffer.from('{"id":"1","jobNameInWorker":"OrderJob","Durable":{"resume":1,"checkpoints":[]},"jobData":"{}"}'));

    assert.deepEqual(job, { id: '1', jobNameInWorker: 'OrderJob', jobData: '{}' });
    assert.equal(durableJobBody(Buffer.from('not json')), undefined);
  });

  it('parses no state on a first run', () => {
    assert.equal(parseDurableState({ id: '1' }), undefined);
    assert.deepEqual(parseDurableState({ durable: {} }), { version: 1, resume: 0, checkpoints: [] });
  });

  it('refuses a step result larger than the limit', async () => {
    const runtime = new DurableRuntime(undefined);

    await assert.rejects(runtime.step('big', () => 'x'.repeat(262_144)), /at most 262144/);
  });

  it('allows at most 1000 durable calls', async () => {
    const runtime = new DurableRuntime(undefined);

    for (let i = 0; i < 1000; i++)
      await runtime.step('s', () => i);

    await assert.rejects(runtime.step('s', () => 0), /at most 1000 durable calls/);
  });

  it('reports a finished step through publish right away', async () => {
    const published: DurableCheckpoint[] = [];
    const runtime = new DurableRuntime(undefined, { publish: async checkpoint => { published.push(checkpoint); } });

    assert.equal(await runtime.step('a', () => 'x'), 'x');
    assert.equal(published.length, 1);
    assert.equal(published[0]!.name, 'a');
    assert.equal(published[0]!.result, '"x"');
    assert.equal(published[0]!.done, true);
  });

  it('is not supported outside a worker', async () => {
    const ctx = createJobContext({
      occurrenceId: OccurrenceId, job: { id: JobId, jobNameInWorker: 'TestJob' }, retryCount: 0, instanceId: 'i', signal: new AbortController().signal, sink: () => {},
    });

    assert.equal(ctx.resume, 0);
    await assert.rejects(ctx.sleep(1000), /only when the job runs in a Milvaion worker/);
  });

  it('is not a permanent failure to suspend', () => {
    assert.equal(new JobSuspendedError(new Date(), 'x').name, 'JobSuspendedError');
    assert.equal(Object.getPrototypeOf(JobSuspendedError.prototype), Error.prototype);
  });
});
