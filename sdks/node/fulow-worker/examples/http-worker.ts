// HTTP worker for PostgreSQL-only Fulow: no RabbitMQ, Kafka or Redis, only the API's worker gateway.
// Run from this package's folder:
//   FULOW_BASE_URL=https://fulow.example.com FULOW_API_KEY=<key> FULOW_WORKER_ID=node-http-worker \
//     node --experimental-strip-types examples/http-worker.ts
import { FulowWorker, workerOptionsFromEnv } from '../src/index.ts';

for (const name of ['FULOW_BASE_URL', 'FULOW_API_KEY', 'FULOW_WORKER_ID']) {
  if (!process.env[name]?.trim()) {
    console.error(`${name} is required.`);
    process.exit(1);
  }
}

const worker = new FulowWorker(workerOptionsFromEnv({ transport: 'http' }));

worker.addJob('SdkHttpJob', ctx => {
  ctx.log(`SdkHttpJob ran on ${ctx.instanceId} (attempt ${ctx.retryCount + 1}).`);

  return { ok: true, language: 'node' };
});

await worker.start();

for (const signal of ['SIGINT', 'SIGTERM'] as const)
  process.once(signal, () => void worker.stop().then(() => process.exit(0)));
