// HTTP worker for PostgreSQL-only Milvaion: no RabbitMQ, Kafka or Redis, only the API's worker gateway.
// Run from this package's folder:
//   MILVAION_BASE_URL=https://milvaion.example.com MILVAION_API_KEY=<key> MILVAION_WORKER_ID=node-http-worker \
//     node --experimental-strip-types examples/http-worker.ts
import { MilvaionWorker, workerOptionsFromEnv } from '../src/index.ts';

for (const name of ['MILVAION_BASE_URL', 'MILVAION_API_KEY', 'MILVAION_WORKER_ID']) {
  if (!process.env[name]?.trim()) {
    console.error(`${name} is required.`);
    process.exit(1);
  }
}

const worker = new MilvaionWorker(workerOptionsFromEnv({ transport: 'http' }));

worker.addJob('SdkHttpJob', ctx => {
  ctx.log(`SdkHttpJob ran on ${ctx.instanceId} (attempt ${ctx.retryCount + 1}).`);

  return { ok: true, language: 'node' };
});

await worker.start();

for (const signal of ['SIGINT', 'SIGTERM'] as const)
  process.once(signal, () => void worker.stop().then(() => process.exit(0)));
