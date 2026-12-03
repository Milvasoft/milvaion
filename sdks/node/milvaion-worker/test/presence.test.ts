import assert from 'node:assert/strict';
import { describe, it } from 'node:test';
import { resolveWorkerOptions } from '../src/options.ts';
import { ForgottenWorkerCheck } from '../src/presence.ts';
import { recordingLogger } from './helpers.ts';

/** A check over a fake clock and a fake Redis: `keys` are the keys that exist, `undefined` means Redis is not connected. */
function check(options: { heartbeatIntervalSeconds?: number; keys?: string[] | undefined } = {}) {
  const logger = recordingLogger();
  const asked: string[][] = [];
  const state = { now: 1_000_000, keys: 'keys' in options ? options.keys : ['P:workers:w', 'P:workers:w:instances:w-1'], registrations: 0 };

  const forgotten = new ForgottenWorkerCheck({
    keyPrefix: 'P:',
    workerId: 'w',
    instanceId: 'w-1',
    heartbeatIntervalSeconds: options.heartbeatIntervalSeconds ?? 30,
    logger,
    now: () => state.now,
    keysExist: async keys => {
      asked.push(keys);

      return state.keys === undefined ? undefined : keys.every(key => state.keys!.includes(key));
    },
    register: async () => {
      state.registrations++;
    },
  });

  return { forgotten, state, asked, logger };
}

describe('ForgottenWorkerCheck', () => {
  it('waits one interval after start before the first check', async () => {
    const { forgotten, state, asked } = check();

    state.now += 29_000;
    await forgotten.afterHeartbeat();

    assert.equal(asked.length, 0);

    state.now += 1_000;
    await forgotten.afterHeartbeat();

    assert.deepEqual(asked, [['P:workers:w', 'P:workers:w:instances:w-1']]);
  });

  it('checks at most once every max(10, heartbeat interval) seconds', async () => {
    const { forgotten, state, asked } = check({ heartbeatIntervalSeconds: 2 });

    for (let i = 0; i < 10; i++) {
      state.now += 2_000;
      await forgotten.afterHeartbeat();
    }

    assert.equal(asked.length, 2);
  });

  it('does not register again while both keys exist', async () => {
    const { forgotten, state } = check();

    state.now += 30_000;
    await forgotten.afterHeartbeat();

    assert.equal(state.registrations, 0);
  });

  it('registers again when the worker key is gone, even though a heartbeat recreated the instance key', async () => {
    const { forgotten, state, logger } = check({ keys: ['P:workers:w:instances:w-1'] });

    state.now += 30_000;
    await forgotten.afterHeartbeat();

    assert.equal(state.registrations, 1);
    assert.ok(logger.lines.some(line => line.startsWith('warn: ') && line.includes('does not know worker instance w-1')), logger.lines.join('\n'));
  });

  it('registers again when the instance key is gone', async () => {
    const { forgotten, state } = check({ keys: ['P:workers:w'] });

    state.now += 30_000;
    await forgotten.afterHeartbeat();

    assert.equal(state.registrations, 1);
  });

  it('skips silently while Redis is not connected', async () => {
    const { forgotten, state, logger } = check({ keys: undefined });

    state.now += 30_000;
    await forgotten.afterHeartbeat();

    assert.equal(state.registrations, 0);
    assert.deepEqual(logger.lines.filter(line => line.startsWith('warn: ')), []);
  });

  it('keeps the key prefix of the Redis options', () => {
    const options = resolveWorkerOptions({ workerId: 'w', redis: { keyPrefix: 'X:' } });

    assert.ok(options.redis && options.redis.keyPrefix === 'X:');
    assert.ok((resolveWorkerOptions({ workerId: 'w' }).redis as { keyPrefix: string }).keyPrefix === 'Milvaion:JobScheduler:');
  });
});
