<?php

declare(strict_types=1);

namespace Milvasoft\Milvaion\Worker\Tests;

use Milvasoft\Milvaion\Worker\Http\GatewayClient;
use Milvasoft\Milvaion\Worker\Http\GatewayException;
use Milvasoft\Milvaion\Worker\Http\HttpClient;
use Milvasoft\Milvaion\Worker\Http\HttpResponse;
use Milvasoft\Milvaion\Worker\Http\StreamHttpClient;
use Milvasoft\Milvaion\Worker\HttpOptions;
use Milvasoft\Milvaion\Worker\JobContext;
use Milvasoft\Milvaion\Worker\JobOptions;
use Milvasoft\Milvaion\Worker\PermanentJobException;
use Milvasoft\Milvaion\Worker\Protocol;
use Milvasoft\Milvaion\Worker\Worker;
use Milvasoft\Milvaion\Worker\WorkerOptions;
use PHPUnit\Framework\TestCase;
use Psr\Log\AbstractLogger;
use Psr\Log\NullLogger;

/**
 * In-memory worker gateway: records every request and answers like the API's gateway.
 */
final class FakeGatewayHttp implements HttpClient
{
    /** @var list<array{method: string, name: string, url: string, query: string, headers: array<string, string>, body: mixed, timeout: float}> */
    public array $requests = [];
    /** @var list<array<string, mixed>> Jobs handed out, one per lease request. */
    public array $jobs = [];
    public int $leaseSeconds = 60;
    /** @var array<string, int> Status answered per endpoint; 200 when not set. */
    public array $statuses = [];
    /** @var list<string> Occurrences the cancellations endpoint reports as cancelled. */
    public array $cancelled = [];
    /** @var list<int> Message ids a renew answer reports as lost (taken over by another instance). */
    public array $lost = [];
    /** @var array<string, \Closure(): void> Runs when a request reaches the endpoint, before it is answered. */
    public array $hooks = [];
    /** Stops the worker after a few empty lease answers, so a test cannot hang. */
    public ?\Closure $stop = null;
    private int $emptyLeases = 0;

    public function request(string $method, string $url, array $headers, ?string $body, float $timeout): HttpResponse
    {
        $position = strpos($url, GatewayClient::PATH);
        $rest = $position === false ? $url : substr($url, $position + strlen(GatewayClient::PATH));
        $parts = explode('?', $rest, 2);
        $name = $parts[0];
        $decoded = $body === null ? null : json_decode($body, true);

        $this->requests[] = [
            'method' => $method,
            'name' => $name,
            'url' => $url,
            'query' => $parts[1] ?? '',
            'headers' => $headers,
            'body' => $decoded,
            'timeout' => $timeout,
        ];

        if (isset($this->hooks[$name])) {
            ($this->hooks[$name])();
        }

        $status = $this->statuses[$name] ?? 200;

        if ($status !== 200) {
            return new HttpResponse($status, (string) json_encode(['message' => "fake {$status}"]));
        }

        if ($name === 'lease') {
            return $this->lease();
        }

        if ($name === 'renew') {
            $leases = is_array($decoded) && is_array($decoded['leases'] ?? null) ? $decoded['leases'] : [];
            $lost = array_values(array_intersect($this->lost, array_column($leases, 'id')));

            return new HttpResponse(200, (string) json_encode(['renewed' => count($leases) - count($lost), 'lost' => $this->lost]));
        }

        if ($name === 'cancellations') {
            $asked = is_array($decoded) && is_array($decoded['occurrenceIds'] ?? null) ? $decoded['occurrenceIds'] : [];

            return new HttpResponse(200, (string) json_encode(['occurrenceIds' => array_values(array_intersect($this->cancelled, $asked))]));
        }

        return new HttpResponse(200, '{"accepted":1}');
    }

    private function lease(): HttpResponse
    {
        if ($this->jobs !== []) {
            $job = array_shift($this->jobs);

            return new HttpResponse(200, (string) json_encode(['leaseSeconds' => $this->leaseSeconds, 'jobs' => [$job]]));
        }

        if (++$this->emptyLeases >= 3 && $this->stop !== null) {
            ($this->stop)();
        }

        usleep(20_000);

        return new HttpResponse(200, (string) json_encode(['leaseSeconds' => $this->leaseSeconds, 'jobs' => []]));
    }

    /** @return list<array<string, mixed>> */
    public function bodies(string $name): array
    {
        $bodies = [];

        foreach ($this->requests as $request) {
            if ($request['name'] === $name) {
                $bodies[] = is_array($request['body']) ? $request['body'] : [];
            }
        }

        return $bodies;
    }

    /** @return list<int> */
    public function statusUpdates(): array
    {
        return array_map(static fn (array $body): int => (int) ($body['status'] ?? -1), $this->bodies('status'));
    }
}

final class MemoryLogger extends AbstractLogger
{
    /** @var list<string> */
    public array $lines = [];

    public function log($level, string|\Stringable $message, array $context = []): void
    {
        $this->lines[] = strtoupper((string) $level) . ' ' . $message;
    }

    public function contains(string $text): bool
    {
        foreach ($this->lines as $line) {
            if (str_contains($line, $text)) {
                return true;
            }
        }

        return false;
    }
}

/** The "http" transport (worker gateway) against an in-memory gateway, and its client against php -S. */
final class HttpTransportTest extends TestCase
{
    private const OCCURRENCE_ID = '0193a6c2-5d1e-7c41-9a3b-2f6e8d4c1b00';
    private const JOB_ID = '0193a6c2-0000-7c41-9a3b-2f6e8d4c1b99';
    private const LEASE_ID = '6f1c2a9e-1b7d-4c3e-9a55-0d6e1f2a3b4c';
    private const API_KEY = 'mvk_test-secret-key-0123456789';
    private const BASE_URL = 'https://milvaion.test/base';

    private MemoryLogger $logger;

    /**
     * A worker on the fake gateway. RabbitMQ and Redis point to a closed port: connecting to
     * either would fail run() within startupTimeout.
     *
     * @param array<string, callable> $handlers
     * @param array<string, mixed> $options WorkerOptions arguments
     */
    private function worker(FakeGatewayHttp $gateway, array $handlers, ?JobOptions $jobOptions = null, array $options = [], ?HttpOptions $http = null): Worker
    {
        $this->logger = new MemoryLogger();

        $workerOptions = new WorkerOptions(...array_merge([
            'workerId' => 'php-http-worker',
            'rabbitMqUrl' => 'amqp://guest:guest@127.0.0.1:1/',
            'redisUrl' => 'redis://127.0.0.1:1',
            'jobHeartbeatInterval' => 0,
            'startupTimeout' => 1,
            'instanceId' => 'php-http-worker-abcd1234',
            'logger' => $this->logger,
            'transport' => 'http',
            'http' => $http ?? new HttpOptions(self::BASE_URL, self::API_KEY, cancellationPollInterval: 0.1),
        ], $options));

        $worker = new Worker($workerOptions, $gateway);

        foreach ($handlers as $name => $handler) {
            $worker->job($name, $handler, $jobOptions);
        }

        $gateway->stop = static function () use ($worker): void {
            $worker->stop();
        };

        // Most tests end once the job has been settled.
        $gateway->hooks['settle'] ??= static function () use ($worker): void {
            $worker->stop();
        };

        return $worker;
    }

    /** @return array<string, mixed> */
    private static function job(int $retryCount = 0, string $name = 'SdkHttpJob'): array
    {
        return [
            'id' => 42,
            'leaseId' => self::LEASE_ID,
            'occurrenceId' => self::OCCURRENCE_ID,
            'retryCount' => $retryCount,
            'redelivered' => false,
            'body' => Protocol::json(['id' => self::JOB_ID, 'displayName' => 'Test', 'jobNameInWorker' => $name, 'jobData' => null]),
        ];
    }

    /** @return array<string, mixed> */
    private static function onlySettle(FakeGatewayHttp $gateway): array
    {
        $settles = $gateway->bodies('settle');
        self::assertCount(1, $settles, 'exactly one settle request');

        return $settles[0];
    }

    public function testLeasedJobIsProcessedAndAcked(): void
    {
        $gateway = new FakeGatewayHttp();
        $gateway->jobs[] = self::job();

        $worker = $this->worker($gateway, ['SdkHttpJob' => function (JobContext $ctx): array {
            $ctx->log('hello from php');

            return ['ok' => true, 'language' => 'php'];
        }]);

        $worker->run();

        $names = array_column($gateway->requests, 'name');
        $this->assertSame('register', $names[0], 'registers first');
        $this->assertContains('heartbeat', $names);

        $register = $gateway->bodies('register')[0];
        $this->assertSame('php-http-worker', $register['workerId']);
        $this->assertSame('php-http-worker-abcd1234', $register['instanceId']);
        $this->assertSame(['SdkHttpJob'], $register['jobTypes']);

        $lease = $gateway->bodies('lease')[0];
        $this->assertSame('php-http-worker', $lease['workerId']);
        $this->assertSame('php-http-worker-abcd1234', $lease['instanceId'], 'the API fences leases by instance');
        $this->assertSame(1, $lease['maxJobs']);
        $this->assertSame([], $lease['excludedJobTypes']);
        $this->assertGreaterThanOrEqual(0, $lease['waitSeconds']);
        $this->assertLessThanOrEqual(20, $lease['waitSeconds']);

        $settle = self::onlySettle($gateway);
        $this->assertSame('php-http-worker', $settle['workerId']);
        $this->assertSame(42, $settle['id']);
        $this->assertSame(self::LEASE_ID, $settle['leaseId']);
        $this->assertSame(GatewayClient::SETTLE_ACK, $settle['settlement']);

        // One status update per request: Running, then Completed with the result.
        $this->assertSame([1, 2], $gateway->statusUpdates());
        $completed = $gateway->bodies('status')[1];
        $this->assertSame(self::OCCURRENCE_ID, $completed['occurrenceId']);
        $this->assertSame(self::JOB_ID, $completed['jobId']);
        $this->assertSame(['ok' => true, 'language' => 'php'], json_decode($completed['result'], true));

        $messages = [];

        foreach ($gateway->requests as $request) {
            if ($request['name'] === 'logs') {
                $this->assertSame('workerId=php-http-worker', $request['query']);

                foreach ($request['body']['logs'] as $entry) {
                    $messages[] = $entry['log']['message'];
                }
            }
        }

        $this->assertContains('hello from php', $messages);

        // The worker said it is leaving.
        $heartbeats = $gateway->bodies('heartbeat');
        $this->assertTrue(end($heartbeats)['isStopping']);
    }

    public function testApiKeyIsSentInTheHeaderAndNeverLogged(): void
    {
        $gateway = new FakeGatewayHttp();
        $gateway->jobs[] = self::job();

        $worker = $this->worker($gateway, ['SdkHttpJob' => fn (JobContext $ctx) => 'done']);
        $worker->run();

        $this->assertNotEmpty($gateway->requests);

        foreach ($gateway->requests as $request) {
            $this->assertSame(self::API_KEY, $request['headers']['X-ApiKey'] ?? null, "X-ApiKey on {$request['name']}");
            $this->assertStringStartsWith(self::BASE_URL . '/api/v1/worker-gateway/', $request['url']);
            $this->assertStringNotContainsString(self::API_KEY, $request['url']);
        }

        $this->assertNotEmpty($this->logger->lines);
        $this->assertFalse($this->logger->contains(self::API_KEY));
    }

    public function testFailingJobIsSettledAsRetryWithTheBackoffDelay(): void
    {
        $gateway = new FakeGatewayHttp();
        $gateway->jobs[] = self::job(retryCount: 1);

        $worker = $this->worker($gateway, ['SdkHttpJob' => function (JobContext $ctx): void {
            throw new \RuntimeException('boom');
        }], new JobOptions(maxRetries: 3, baseRetryDelay: 4));

        $worker->run();

        $settle = self::onlySettle($gateway);
        $this->assertSame(GatewayClient::SETTLE_RETRY, $settle['settlement']);
        $this->assertSame(2, $settle['retryCount'], 'retry count of the next attempt');
        $this->assertSame(3, $settle['maxRetries']);
        // baseRetryDelay * 2^retryCount
        $this->assertSame(8, $settle['delaySeconds']);
        $this->assertNotContains(3, $gateway->statusUpdates(), 'not Failed while retries are left');
    }

    public function testJobOutOfRetriesIsDeadLettered(): void
    {
        $gateway = new FakeGatewayHttp();
        $gateway->jobs[] = self::job(retryCount: 3);

        $worker = $this->worker($gateway, ['SdkHttpJob' => function (JobContext $ctx): void {
            throw new \RuntimeException('still broken');
        }], new JobOptions(maxRetries: 3, baseRetryDelay: 4));

        $worker->run();

        $settle = self::onlySettle($gateway);
        $this->assertSame(GatewayClient::SETTLE_DEAD_LETTER, $settle['settlement']);
        $this->assertSame(3, $settle['retryCount']);
        $this->assertSame(3, $settle['maxRetries']);
        $this->assertSame(3, $settle['status']);
        $this->assertStringStartsWith('Max retries (3) exceeded.', $settle['exception']);
        $this->assertSame(3, $gateway->statusUpdates()[array_key_last($gateway->statusUpdates())]);
    }

    public function testPermanentErrorIsDeadLettered(): void
    {
        $gateway = new FakeGatewayHttp();
        $gateway->jobs[] = self::job();

        $worker = $this->worker($gateway, ['SdkHttpJob' => function (JobContext $ctx): void {
            throw new PermanentJobException('bad input');
        }]);

        $worker->run();

        $settle = self::onlySettle($gateway);
        $this->assertSame(GatewayClient::SETTLE_DEAD_LETTER, $settle['settlement']);
        $this->assertSame(0, $settle['retryCount']);
        $this->assertSame(0, $settle['maxRetries']);
        $this->assertSame(3, $settle['status']);
        $this->assertStringStartsWith('[PERMANENT FAILURE] ', $settle['exception']);
        $this->assertStringContainsString('bad input', $settle['exception']);
    }

    public function testUnknownJobTypeIsDeadLettered(): void
    {
        $gateway = new FakeGatewayHttp();
        $gateway->jobs[] = self::job(name: 'NotRegistered');

        $worker = $this->worker($gateway, ['SdkHttpJob' => fn (JobContext $ctx) => null]);
        $worker->run();

        $settle = self::onlySettle($gateway);
        $this->assertSame(GatewayClient::SETTLE_DEAD_LETTER, $settle['settlement']);
        $this->assertStringContainsString('NotRegistered', $settle['exception']);
    }

    public function testConflictOnSettleDoesNotCrashTheWorker(): void
    {
        $gateway = new FakeGatewayHttp();
        $gateway->jobs[] = self::job();
        $gateway->statuses['settle'] = 409;

        $worker = $this->worker($gateway, ['SdkHttpJob' => fn (JobContext $ctx) => 'done']);
        $worker->run();

        // A 409 is not repeated: the lease is gone and the job is delivered again.
        $this->assertCount(1, $gateway->bodies('settle'));
        $this->assertTrue($this->logger->contains('after its lease had been lost'));
        $heartbeats = $gateway->bodies('heartbeat');
        $this->assertTrue(end($heartbeats)['isStopping'], 'the worker shut down normally');
    }

    public function testCancellationFromTheGatewayStopsTheRunningJob(): void
    {
        $gateway = new FakeGatewayHttp();
        $gateway->jobs[] = self::job();
        $gateway->cancelled = [self::OCCURRENCE_ID];

        $worker = $this->worker($gateway, ['SdkHttpJob' => function (JobContext $ctx): string {
            // Without ext-pcntl the job must call its context for a cancel to take effect.
            for ($i = 0; $i < 200; $i++) {
                $ctx->throwIfAborted();
                usleep(50_000);
            }

            return 'not cancelled';
        }]);

        $started = microtime(true);
        $worker->run();

        $this->assertLessThan(8, microtime(true) - $started, 'the job was stopped early');

        $asked = $gateway->bodies('cancellations');
        $this->assertNotEmpty($asked);
        $this->assertSame([self::OCCURRENCE_ID], $asked[0]['occurrenceIds']);
        $this->assertSame('php-http-worker', $asked[0]['workerId']);
        $this->assertSame(0, $asked[0]['waitSeconds']);

        $statuses = $gateway->statusUpdates();
        $this->assertSame(4, end($statuses), 'Cancelled');
        $this->assertSame(GatewayClient::SETTLE_ACK, self::onlySettle($gateway)['settlement']);
    }

    public function testLeaseIsRenewedAndAConflictStopsRenewing(): void
    {
        $gateway = new FakeGatewayHttp();
        $gateway->leaseSeconds = 1;
        $gateway->jobs[] = self::job();
        $gateway->statuses['renew'] = 409;

        $worker = $this->worker($gateway, ['SdkHttpJob' => function (JobContext $ctx): string {
            $until = microtime(true) + 1.8;

            while (microtime(true) < $until) {
                $ctx->isAborted();
                usleep(50_000);
            }

            return 'done';
        }]);

        $worker->run();

        $renewals = $gateway->bodies('renew');
        $this->assertCount(1, $renewals, 'no renewal after the lease was lost');
        $this->assertSame('php-http-worker', $renewals[0]['workerId']);
        $this->assertSame([['id' => 42, 'leaseId' => self::LEASE_ID]], $renewals[0]['leases']);
        $this->assertTrue($this->logger->contains('Lost the lease of job message 42'));
        // The outcome is still reported; the gateway decides whether it counts.
        $this->assertSame(GatewayClient::SETTLE_ACK, self::onlySettle($gateway)['settlement']);
    }

    public function testLeaseLostToAnotherInstanceCancelsTheRunWithoutSettling(): void
    {
        $gateway = new FakeGatewayHttp();
        $gateway->leaseSeconds = 1;
        $gateway->jobs[] = self::job();
        $gateway->lost = [42];

        $worker = $this->worker($gateway, ['SdkHttpJob' => function (JobContext $ctx): string {
            // Without ext-pcntl the job must call its context for the cancel to take effect.
            for ($i = 0; $i < 600; $i++) {
                $ctx->throwIfAborted();
                usleep(50_000);
            }

            return 'not cancelled';
        }]);

        $started = microtime(true);
        $worker->run();

        $this->assertLessThan(15, microtime(true) - $started, 'the job was stopped early');
        $this->assertNotEmpty($gateway->bodies('renew'));
        $this->assertTrue($this->logger->contains('Lost the lease of job message 42 (occurrence ' . self::OCCURRENCE_ID . ') to another instance. Cancelling its run.'));
        // The other instance reports and settles the job: nothing from this one, not even a requeue.
        $this->assertSame([], $gateway->bodies('settle'));
        $this->assertSame([1], $gateway->statusUpdates(), 'only Running, no final status');
        $this->assertCount(1, $gateway->bodies('renew'), 'a lost lease is not renewed again');
    }

    public function testLostIdOfAnotherMessageDoesNotCancelTheRun(): void
    {
        $gateway = new FakeGatewayHttp();
        $gateway->leaseSeconds = 1;
        $gateway->jobs[] = self::job();
        $gateway->lost = [999];

        $worker = $this->worker($gateway, ['SdkHttpJob' => function (JobContext $ctx): string {
            $until = microtime(true) + 1.5;

            while (microtime(true) < $until) {
                $ctx->throwIfAborted();
                usleep(50_000);
            }

            return 'done';
        }]);

        $worker->run();

        $this->assertNotEmpty($gateway->bodies('renew'));
        $this->assertFalse($this->logger->contains('to another instance'));
        $settle = self::onlySettle($gateway);
        $this->assertSame(GatewayClient::SETTLE_ACK, $settle['settlement']);
        $this->assertSame(self::LEASE_ID, $settle['leaseId']);
        $this->assertSame([1, 2], $gateway->statusUpdates());
    }

    public function testRenewAnswerIsReadWithOrWithoutTheLostList(): void
    {
        $http = new class () implements HttpClient {
            public string $answer = '';

            public function request(string $method, string $url, array $headers, ?string $body, float $timeout): HttpResponse
            {
                return new HttpResponse(200, $this->answer);
            }
        };

        $client = new GatewayClient(new HttpOptions(self::BASE_URL, self::API_KEY), 'w', $http, new NullLogger());
        $leases = [['id' => 42, 'leaseId' => self::LEASE_ID]];

        // Older APIs answer without the lost list.
        $http->answer = '{"renewed":1}';
        $this->assertSame(['renewed' => 1, 'lost' => []], $client->renew($leases));

        $http->answer = '{"Renewed":0,"Lost":[42,"43","x"]}';
        $this->assertSame(['renewed' => 0, 'lost' => [42, 43]], $client->renew($leases));
    }

    public function testShutdownReturnsTheRunningJobToTheQueue(): void
    {
        $gateway = new FakeGatewayHttp();
        $gateway->jobs[] = self::job();

        $worker = $this->worker($gateway, ['SdkHttpJob' => function (JobContext $ctx): string {
            for ($i = 0; $i < 100; $i++) {
                $ctx->throwIfAborted();
                usleep(50_000);
            }

            return 'finished';
        }], options: ['shutdownTimeout' => 0.3]);

        // SIGTERM arrives while the job runs (its first status update is on the way).
        $gateway->hooks['status'] = static function () use ($worker): void {
            $worker->stop();
        };

        $started = microtime(true);
        $worker->run();

        $this->assertLessThan(4, microtime(true) - $started);
        $this->assertSame(GatewayClient::SETTLE_REQUEUE, self::onlySettle($gateway)['settlement']);
    }

    public function testNoBrokerOrRedisConnectionInHttpMode(): void
    {
        $gateway = new FakeGatewayHttp();
        $gateway->jobs[] = self::job();

        // RabbitMQ and Redis point to a closed port and startupTimeout is 1s: run() would throw
        // if either were connected. Every request goes to the gateway.
        $worker = $this->worker($gateway, ['SdkHttpJob' => fn (JobContext $ctx) => 'done']);
        $worker->run();

        $this->assertSame(GatewayClient::SETTLE_ACK, self::onlySettle($gateway)['settlement']);
        $this->assertFalse($this->logger->contains('Redis'));
        $this->assertFalse($this->logger->contains('RabbitMQ'));
        $this->assertFalse($this->logger->contains('Kafka'));
    }

    public function testRefusedRegistrationFailsAtOnceWithoutTheKey(): void
    {
        $gateway = new FakeGatewayHttp();
        $gateway->statuses['register'] = 401;

        $worker = $this->worker($gateway, ['SdkHttpJob' => fn (JobContext $ctx) => 'done'], options: ['startupTimeout' => 30]);
        $started = microtime(true);

        try {
            $worker->run();
            $this->fail('run() should have failed');
        } catch (\RuntimeException $e) {
            $this->assertStringContainsString('refused to register', $e->getMessage());
            $this->assertStringContainsString('401', $e->getMessage());
            $this->assertStringNotContainsString(self::API_KEY, $e->getMessage());
        }

        $this->assertLessThan(5, microtime(true) - $started, 'a refused key is not retried until startupTimeout');
        $this->assertCount(1, $gateway->bodies('register'));
    }

    public function testUnreachableGatewayIsRetriedUntilStartupTimeout(): void
    {
        $http = new class () implements HttpClient {
            public int $calls = 0;

            public function request(string $method, string $url, array $headers, ?string $body, float $timeout): HttpResponse
            {
                $this->calls++;

                throw new GatewayException('No answer: Connection refused');
            }
        };

        $logger = new MemoryLogger();
        $worker = new Worker(new WorkerOptions('w', startupTimeout: 3, logger: $logger, transport: 'http', http: new HttpOptions(self::BASE_URL, self::API_KEY)), $http);
        $worker->job('SdkHttpJob', fn (JobContext $ctx) => null);

        try {
            $worker->run();
            $this->fail('run() should have failed');
        } catch (\RuntimeException $e) {
            $this->assertStringContainsString('Could not reach the worker gateway within 3', $e->getMessage());
        }

        $this->assertGreaterThan(1, $http->calls, 'tried again');
        $this->assertTrue($logger->contains('Could not reach the worker gateway'));
    }

    public function testSettleRetriesTransientErrors(): void
    {
        $gateway = new FakeGatewayHttp();
        $gateway->statuses['settle'] = 503;
        $client = new GatewayClient(new HttpOptions(self::BASE_URL, self::API_KEY), 'w', $gateway, new NullLogger());
        $client->retryDelay = 0.01;

        try {
            $client->settle(['id' => 1, 'leaseId' => self::LEASE_ID, 'settlement' => 0]);
            $this->fail('settle should have failed');
        } catch (GatewayException $e) {
            $this->assertSame(503, $e->status);
            $this->assertTrue($e->isTransient());
        }

        $this->assertCount(3, $gateway->bodies('settle'));

        $gateway->statuses['settle'] = 400;
        $gateway->requests = [];

        try {
            $client->settle(['id' => 1, 'leaseId' => self::LEASE_ID, 'settlement' => 0]);
            $this->fail('settle should have failed');
        } catch (GatewayException $e) {
            $this->assertSame(400, $e->status);
            $this->assertFalse($e->isTransient());
        }

        $this->assertCount(1, $gateway->bodies('settle'), 'a client error is not repeated');

        $gateway->statuses['settle'] = 409;
        $this->assertFalse($client->settle(['id' => 1, 'leaseId' => self::LEASE_ID, 'settlement' => 0]));
    }

    public function testLongPollTimeoutIsTheWaitPlusTheRequestTimeout(): void
    {
        $gateway = new FakeGatewayHttp();
        $client = new GatewayClient(new HttpOptions(self::BASE_URL, self::API_KEY, requestTimeout: 10, leaseWait: 20), 'w', $gateway, new NullLogger());

        $client->lease(1);
        $client->lease(1, [], 45);
        $client->cancellations([self::OCCURRENCE_ID], 0);

        $this->assertSame(20, $gateway->requests[0]['body']['waitSeconds']);
        $this->assertEqualsWithDelta(30.0, $gateway->requests[0]['timeout'], 0.001);
        $this->assertSame(30, $gateway->requests[1]['body']['waitSeconds'], 'at most 30 seconds');
        $this->assertEqualsWithDelta(10.0, $gateway->requests[2]['timeout'], 0.001);
    }

    public function testOptionsFromEnvironment(): void
    {
        $o = WorkerOptions::fromEnv([
            'MILVAION_WORKER_ID' => 'w',
            'MILVAION_TRANSPORT' => 'http',
            'MILVAION_BASE_URL' => 'https://api.example.com/milvaion/',
            'MILVAION_API_KEY' => 'k1',
        ]);

        $this->assertTrue($o->usesHttp());
        $this->assertFalse($o->usesKafka());
        $this->assertSame('https://api.example.com/milvaion', $o->http->baseUrl);
        $this->assertSame('k1', $o->http->apiKey);
        $this->assertSame(30.0, $o->http->requestTimeout);
        $this->assertSame(20, $o->http->leaseWait);

        // The MILVAION_HTTP_* names win over the short ones.
        $h = HttpOptions::fromEnv([
            'MILVAION_BASE_URL' => 'https://short.example.com',
            'MILVAION_HTTP_BASE_URL' => 'http://long.example.com:8080',
            'MILVAION_API_KEY' => 'short',
            'MILVAION_HTTP_API_KEY' => 'long',
            'MILVAION_HTTP_REQUEST_TIMEOUT_SECONDS' => '5',
            'MILVAION_HTTP_LEASE_WAIT_SECONDS' => '10',
        ]);

        $this->assertSame('http://long.example.com:8080', $h->baseUrl);
        $this->assertSame('long', $h->apiKey);
        $this->assertSame(5.0, $h->requestTimeout);
        $this->assertSame(10, $h->leaseWait);

        // Named arguments win over the environment.
        $this->assertSame(3, HttpOptions::fromEnv(['MILVAION_HTTP_LEASE_WAIT_SECONDS' => '10'], leaseWait: 3)->leaseWait);

        // The HTTP variables are not read (nor validated) on other transports.
        $this->assertFalse(WorkerOptions::fromEnv(['MILVAION_WORKER_ID' => 'w', 'MILVAION_BASE_URL' => 'not a url'])->usesHttp());

        $this->expectExceptionMessage('MILVAION_HTTP_LEASE_WAIT_SECONDS must be a number');
        HttpOptions::fromEnv(['MILVAION_HTTP_LEASE_WAIT_SECONDS' => 'soon']);
    }

    public function testOptionLimitsAndValidation(): void
    {
        $o = new HttpOptions(self::BASE_URL, self::API_KEY, requestTimeout: 0, leaseWait: 45);
        $this->assertSame(1.0, $o->requestTimeout);
        $this->assertSame(30, $o->leaseWait);
        $this->assertSame(0, (new HttpOptions(leaseWait: -5))->leaseWait);

        // Other transports do not need the HTTP settings.
        $this->assertSame('rabbitmq', (new WorkerOptions('w'))->transport);

        $invalid = [
            'missing url' => [null, self::API_KEY, 'baseUrl'],
            'other scheme' => ['ftp://milvaion.test', self::API_KEY, 'baseUrl'],
            'no host' => ['https://', self::API_KEY, 'baseUrl'],
            'query' => ['https://milvaion.test/?a=1', self::API_KEY, 'query'],
            'missing key' => [self::BASE_URL, null, 'apiKey is required'],
            'line break in key' => [self::BASE_URL, "a\r\nX-Other: b", 'line breaks'],
        ];

        foreach ($invalid as $case => [$url, $key, $message]) {
            try {
                new WorkerOptions('w', transport: 'http', http: new HttpOptions($url, $key));
                $this->fail("{$case} should be refused");
            } catch (\InvalidArgumentException $e) {
                $this->assertStringContainsString($message, $e->getMessage(), $case);
            }
        }
    }

    public function testApiKeyIsHiddenFromDumps(): void
    {
        $o = new HttpOptions(self::BASE_URL, self::API_KEY);
        $dump = print_r($o, true);

        $this->assertStringNotContainsString(self::API_KEY, $dump);
        $this->assertStringContainsString(self::BASE_URL, $dump);
    }

    public function testStreamClientAgainstABuiltInWebServer(): void
    {
        $server = self::startServer();

        if ($server === null) {
            $this->markTestSkipped('Could not start the PHP built-in web server.');
        }

        [$process, $port] = $server;

        try {
            $base = "http://127.0.0.1:{$port}/base";
            $http = new StreamHttpClient();
            $response = $http->request('POST', "{$base}/api/v1/worker-gateway/status", [
                'X-ApiKey' => self::API_KEY,
                'Content-Type' => 'application/json; charset=utf-8',
            ], '{"status":1}', 5);

            $this->assertSame(200, $response->status);
            $echo = json_decode($response->body, true);
            $this->assertSame('POST', $echo['method']);
            $this->assertSame('/base/api/v1/worker-gateway/status', $echo['path']);
            $this->assertSame(self::API_KEY, $echo['apiKey']);
            $this->assertSame('{"status":1}', $echo['body']);

            $client = new GatewayClient(new HttpOptions($base, self::API_KEY, requestTimeout: 5), 'php-http-worker', $http, new NullLogger());

            // logs carries the worker id in the query string.
            $client->post((string) $client->pathOf(Protocol::QUEUE_WORKER_LOGS), '{"logs":[],"count":0}');

            // settle answers 409: the lease is gone.
            $this->assertFalse($client->settle(['id' => 1, 'leaseId' => self::LEASE_ID, 'settlement' => 0]));

            // heartbeat answers 401 with a message.
            try {
                $client->post('heartbeat', '{}');
                $this->fail('heartbeat should have failed');
            } catch (GatewayException $e) {
                $this->assertSame(401, $e->status);
                $this->assertFalse($e->isTransient());
                $this->assertStringContainsString('refused heartbeat', $e->getMessage());
                $this->assertStringNotContainsString(self::API_KEY, $e->getMessage());
            }
        } finally {
            proc_terminate($process);
            proc_close($process);
        }

        // Nothing listens any more: no answer at all.
        try {
            $http->request('GET', "http://127.0.0.1:{$port}/api/v1/worker-gateway/ping", ['X-ApiKey' => self::API_KEY], null, 2);
            $this->fail('the request should have failed');
        } catch (GatewayException $e) {
            $this->assertSame(0, $e->status);
            $this->assertTrue($e->isTransient());
        }
    }

    public function testStatusLineParsing(): void
    {
        $this->assertSame(409, StreamHttpClient::status(['HTTP/1.1 409 Conflict', 'Content-Type: application/json']));
        $this->assertSame(200, StreamHttpClient::status(['HTTP/1.1 100 Continue', 'HTTP/1.1 200 OK']));
        $this->assertNull(StreamHttpClient::status(['garbage']));
    }

    /** @return array{0: resource, 1: int}|null */
    private static function startServer(): ?array
    {
        $socket = @stream_socket_server('tcp://127.0.0.1:0', $errno, $error);

        if ($socket === false) {
            return null;
        }

        $name = (string) stream_socket_get_name($socket, false);
        fclose($socket);
        $port = (int) substr($name, (int) strrpos($name, ':') + 1);
        $log = sys_get_temp_dir() . '/milvaion-php-gateway-' . getmypid() . '.log';

        $process = proc_open(
            [PHP_BINARY, '-S', "127.0.0.1:{$port}", __DIR__ . '/fixtures/gateway-router.php'],
            [0 => ['pipe', 'r'], 1 => ['file', $log, 'a'], 2 => ['file', $log, 'a']],
            $pipes,
        );

        if (!is_resource($process)) {
            return null;
        }

        for ($i = 0; $i < 50; $i++) {
            $connection = @fsockopen('127.0.0.1', $port, $errno, $error, 0.2);

            if ($connection !== false) {
                fclose($connection);

                return [$process, $port];
            }

            usleep(100_000);
        }

        proc_terminate($process);
        proc_close($process);

        return null;
    }
}
