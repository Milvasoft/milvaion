<?php

declare(strict_types=1);

namespace Milvasoft\Milvaion\Worker\Http;

use Milvasoft\Milvaion\Worker\AbortReason;
use Milvasoft\Milvaion\Worker\CancellationRegistry;
use Milvasoft\Milvaion\Worker\Delivery;
use Milvasoft\Milvaion\Worker\JobStatus;
use Milvasoft\Milvaion\Worker\Processor;
use Milvasoft\Milvaion\Worker\Protocol;
use Milvasoft\Milvaion\Worker\Publisher;
use Milvasoft\Milvaion\Worker\RetryRequest;
use Milvasoft\Milvaion\Worker\WorkerOptions;
use Psr\Log\LoggerInterface;

/**
 * Runs a worker on the API's worker gateway (WorkerOptions transport "http", PostgreSQL-only mode,
 * docs/portaldocs/37-worker-gateway.md). No broker client and no Redis connection is made.
 *
 * The worker process asks for one job at a time with a long poll (a PHP worker process runs one
 * job at a time), runs it through the same Processor as the RabbitMQ and Kafka transports and
 * settles its outcome with the gateway. While the job runs, the worker's housekeeping calls
 * service(), which renews the lease every third of its lifetime and asks the gateway whether the
 * job was cancelled. It is also the worker's publisher: registrations, heartbeats, status updates
 * and logs are posted to the gateway, and a dead letter settles the job's lease.
 *
 * Everything here runs in the worker process; job processes report back to it.
 *
 * @internal
 */
final class HttpTransport implements Publisher
{
    /** Jobs asked for per lease request: a PHP worker process runs one job at a time. */
    private const MAX_JOBS = 1;
    private const MAX_LOGS_PER_REQUEST = 1000;
    private const MAX_RENEW_PER_REQUEST = 500;
    private const MAX_CANCELLATION_IDS = 1000;

    /** Seconds to wait after a failed lease or cancellation request. */
    public float $errorDelay = 5;
    /** An empty lease answer that came sooner than this is followed by a pause (the API answers at once while it stops). */
    public float $minPollTime = 1;

    private ?Processor $processor = null;
    /** @var (\Closure(int): void)|null */
    private ?\Closure $onJobCountChanged = null;
    /** @var (\Closure(): void)|null */
    private ?\Closure $register = null;
    /** @var array<int, Lease> leases of running jobs, by lease row id */
    private array $held = [];
    private float $leaseSeconds = 60;
    private float $nextRenew = 0;
    private float $nextCancellationPoll = 0;
    private bool $stopping = false;

    public function __construct(
        private readonly WorkerOptions $options,
        private readonly GatewayClient $client,
        private readonly CancellationRegistry $cancellations,
        private readonly LoggerInterface $logger,
    ) {
    }

    /**
     * Connects the transport to the worker's processor; the processor is created after its publisher.
     *
     * @param \Closure(int): void $onJobCountChanged Receives the number of running jobs (0 or 1).
     */
    public function bind(Processor $processor, \Closure $onJobCountChanged): void
    {
        $this->processor = $processor;
        $this->onJobCountChanged = $onJobCountChanged;
    }

    public function client(): GatewayClient
    {
        return $this->client;
    }

    /**
     * Registers the instance through $register, repeated until startupTimeout while the API
     * cannot be reached. A refused key or worker id fails at once.
     *
     * @param \Closure(): void $register
     */
    public function start(\Closure $register): void
    {
        $this->register = $register;
        $base = $this->client->baseUrl();
        $deadline = microtime(true) + $this->options->startupTimeout;

        while (true) {
            try {
                $register();

                break;
            } catch (\Throwable $e) {
                if (!GatewayException::transient($e)) {
                    throw new \RuntimeException("The worker gateway at {$base} refused to register the worker: {$e->getMessage()}", 0, $e);
                }

                $this->logger->warning("Could not reach the worker gateway at {$base}: {$e->getMessage()}");

                if (microtime(true) + 2 > $deadline) {
                    throw new \RuntimeException("Could not reach the worker gateway within {$this->options->startupTimeout}s: {$e->getMessage()}", 0, $e);
                }

                sleep(2);
            }
        }

        $this->logger->info("Leasing jobs from {$base} over HTTP.");
    }

    /**
     * One round of the worker loop: a long poll for a job, which then runs to its end. Waits no
     * longer than $maxWait seconds, so heartbeats stay on time.
     */
    public function step(float $maxWait): void
    {
        $processor = $this->processor();

        if ($this->stopping || $processor->stopRequested()) {
            return;
        }

        $started = microtime(true);

        try {
            $answer = $this->client->lease(self::MAX_JOBS, [], (int) max(0, min($this->options->http->leaseWait, floor($maxWait))));
        } catch (\Throwable $e) {
            $this->logger->warning('Could not lease jobs. Trying again in ' . Processor::seconds($this->errorDelay) . "s: {$e->getMessage()}");

            if ($e instanceof GatewayException && $e->status === 403) {
                // The API does not know this worker for the key any more: register again.
                $this->registerAgain();
            }

            $this->pause($this->errorDelay);

            return;
        }

        $seconds = GatewayClient::property($answer, 'leaseSeconds');

        if (is_numeric($seconds) && $seconds > 0) {
            $this->leaseSeconds = (float) $seconds;
        }

        $jobs = GatewayClient::property($answer, 'jobs');
        $leases = [];

        foreach (is_array($jobs) ? $jobs : [] as $job) {
            if (is_array($job)) {
                $leases[] = Lease::fromJob($job);
            }
        }

        $take = $this->stopping || $processor->stopRequested() ? [] : array_slice($leases, 0, self::MAX_JOBS);

        foreach (array_slice($leases, count($take)) as $lease) {
            // Not taken: back to the queue right away instead of holding the lease until it expires.
            $this->settle($lease, GatewayClient::SETTLE_REQUEUE);
        }

        foreach ($take as $lease) {
            $this->run($lease);
        }

        if ($leases === [] && microtime(true) - $started < $this->minPollTime) {
            $this->pause($this->minPollTime);
        }
    }

    /** Called regularly while a job runs: renews its lease and asks whether it was cancelled. */
    public function service(): void
    {
        $active = array_values(array_filter($this->held, static fn (Lease $lease): bool => !$lease->settled && !$lease->lost));

        if ($active === []) {
            return;
        }

        $now = microtime(true);

        if ($now >= $this->nextRenew) {
            $this->nextRenew = $now + $this->leaseSeconds / 3;

            foreach (array_chunk($active, self::MAX_RENEW_PER_REQUEST) as $chunk) {
                $this->renew($chunk);
            }
        }

        if ($now >= $this->nextCancellationPoll) {
            $this->nextCancellationPoll = $now + $this->options->http->cancellationPollInterval;
            $this->pollCancellations();
        }
    }

    /** Stops leasing. A running job carries on and can still settle and report. */
    public function stop(): void
    {
        $this->stopping = true;
    }

    /**
     * Maps the processor's RabbitMQ-named destinations to the gateway's endpoints. A dead letter
     * settles the job's lease.
     */
    public function publish(string $exchange, string $routingKey, string $body, bool $persistent = true, ?string $correlationId = null, ?array $headers = null): void
    {
        if ($exchange === Protocol::EXCHANGE_DEAD_LETTER) {
            $this->deadLetter($body, $correlationId, $headers ?? []);

            return;
        }

        $path = $exchange === '' ? $this->client->pathOf($routingKey) : null;

        if ($path === null) {
            throw new \InvalidArgumentException("No worker gateway endpoint for exchange '{$exchange}' and routing key '{$routingKey}'.");
        }

        if ($routingKey === Protocol::QUEUE_WORKER_LOGS) {
            $this->sendLogs($path, $body);

            return;
        }

        $this->client->post($path, $body);
    }

    private function processor(): Processor
    {
        if ($this->processor === null) {
            throw new \LogicException('The HTTP transport has no processor.');
        }

        return $this->processor;
    }

    private function run(Lease $lease): void
    {
        $now = microtime(true);
        $this->held[$lease->id] = $lease;
        $this->nextRenew = $now + $this->leaseSeconds / 3;
        $this->nextCancellationPoll = $now + $this->options->http->cancellationPollInterval;

        if ($this->onJobCountChanged !== null) {
            ($this->onJobCountChanged)(1);
        }

        try {
            $this->processor()->handle($this->delivery($lease));
        } finally {
            unset($this->held[$lease->id]);

            if ($this->onJobCountChanged !== null) {
                ($this->onJobCountChanged)(0);
            }
        }

        // The processor settles every outcome; give back anything it did not.
        if (!$lease->settled) {
            $this->settle($lease, GatewayClient::SETTLE_REQUEUE);
        }
    }

    private function delivery(Lease $lease): Delivery
    {
        return new Delivery(
            $lease->body,
            ['OccurrenceId' => $lease->occurrenceId, 'x-retry-count' => $lease->retryCount],
            $lease->occurrenceId,
            $lease->redelivered,
            function () use ($lease): void {
                $this->settle($lease, GatewayClient::SETTLE_ACK);
            },
            function (bool $requeue) use ($lease): void {
                if ($requeue) {
                    $this->settle($lease, GatewayClient::SETTLE_REQUEUE);
                } else {
                    $this->settle($lease, GatewayClient::SETTLE_DEAD_LETTER, ['retryCount' => $lease->retryCount, 'exception' => 'The worker rejected the message.']);
                }
            },
            function (string $reason) use ($lease): void {
                $this->settle($lease, GatewayClient::SETTLE_DEAD_LETTER, ['retryCount' => $lease->retryCount, 'exception' => "The worker rejected the message: {$reason}"]);
            },
            function (RetryRequest $request) use ($lease): void {
                // The API waits out the delay, so the job holds no slot of the worker meanwhile.
                $this->settle($lease, GatewayClient::SETTLE_RETRY, [
                    'retryCount' => $request->retryCount,
                    'maxRetries' => $request->maxRetries,
                    'delaySeconds' => max(0, (int) round($request->notBefore - microtime(true))),
                ]);
            },
            'the worker gateway',
        );
    }

    /**
     * Settles the job as a dead letter. The API keeps the job data it has, so only the failure is sent.
     *
     * @param array<string, mixed> $headers
     */
    private function deadLetter(string $body, ?string $correlationId, array $headers): void
    {
        $lease = null;

        foreach ($this->held as $candidate) {
            if (!$candidate->settled && strcasecmp($candidate->occurrenceId, (string) $correlationId) === 0) {
                $lease = $candidate;

                break;
            }
        }

        if ($lease === null) {
            $this->logger->warning("Occurrence {$correlationId} could not be dead-lettered: its job is not leased any more.");

            return;
        }

        $message = json_decode($body, true);
        $status = is_array($message) ? ($message['status'] ?? null) : null;
        $exception = is_array($message) ? ($message['exception'] ?? null) : null;

        $this->settle($lease, GatewayClient::SETTLE_DEAD_LETTER, [
            'retryCount' => Processor::parseRetryCount($headers),
            'maxRetries' => self::intValue($headers['MaxRetries'] ?? null),
            'exception' => is_string($exception) ? $exception : null,
            'status' => is_int($status) ? $status : JobStatus::Failed->value,
        ]);
    }

    /** @param array<string, mixed> $fields */
    private function settle(Lease $lease, int $settlement, array $fields = []): void
    {
        if ($lease->settled) {
            return;
        }

        // Also when the request fails: nothing renews the lease any more.
        $lease->settled = true;

        $request = array_merge([
            'id' => $lease->id,
            'leaseId' => $lease->leaseId,
            'settlement' => $settlement,
            'retryCount' => 0,
            'maxRetries' => 0,
            'delaySeconds' => 0,
            'exception' => null,
            'status' => JobStatus::Failed->value,
        ], $fields);

        try {
            if (!$this->client->settle($request)) {
                $lease->lost = true;
                $this->logger->warning("Job message {$lease->id} was settled after its lease had been lost. The API delivers it again.");
            }
        } catch (\Throwable $e) {
            $this->logger->error("Could not settle job message {$lease->id} (settlement {$settlement}). The API delivers it again when its lease expires: {$e->getMessage()}");
        }
    }

    /** @param list<Lease> $leases */
    private function renew(array $leases): void
    {
        try {
            $answer = $this->client->renew(array_map(static fn (Lease $lease): array => $lease->key(), $leases));
        } catch (GatewayException $e) {
            if ($e->status !== 409) {
                $this->logger->warning("Could not renew the lease of the running job: {$e->getMessage()}");

                return;
            }

            if (count($leases) === 1) {
                $leases[0]->lost = true;
                $this->logger->warning("Lost the lease of job message {$leases[0]->id}. The API delivers it again.");

                return;
            }

            foreach ($leases as $lease) {
                $this->renew([$lease]);
            }

            return;
        } catch (\Throwable $e) {
            $this->logger->warning("Could not renew the lease of the running job: {$e->getMessage()}");

            return;
        }

        $lost = 0;

        foreach ($answer['lost'] as $id) {
            foreach ($leases as $lease) {
                if ($lease->id === $id && $this->loseLease($lease)) {
                    $lost++;
                }
            }
        }

        if ($answer['renewed'] + $lost < count($leases)) {
            $this->logger->warning('Lost the lease of a running job. The API delivers it again.');
        }
    }

    /**
     * The gateway does not hold the lease of a running job for this instance any more: another
     * instance may run the job now. Stops this run without a final status or settlement, which the
     * API would refuse. Lease ids are never replaced here (a worker process leases again only after
     * its job has ended), so the lease sent in the renew request is still the job's lease.
     */
    private function loseLease(Lease $lease): bool
    {
        if ($lease->settled || $lease->lost || ($this->held[$lease->id] ?? null) !== $lease) {
            return false;
        }

        // Nothing renews or settles it any more.
        $lease->lost = true;
        $lease->settled = true;
        $this->logger->warning("Lost the lease of job message {$lease->id} (occurrence {$lease->occurrenceId}) to another instance. Cancelling its run.");
        $this->cancellations->abort($lease->occurrenceId, AbortReason::LeaseLost, 'The lease of the job was taken over by another worker instance.');

        return true;
    }

    /** Asks whether a running job was cancelled. Does not wait: a running job keeps this process busy. */
    private function pollCancellations(): void
    {
        $ids = array_slice($this->cancellations->ids(), 0, self::MAX_CANCELLATION_IDS);

        if ($ids === []) {
            return;
        }

        try {
            $cancelled = $this->client->cancellations($ids, 0);
        } catch (\Throwable $e) {
            $this->logger->warning('Could not ask for cancellations. Trying again in ' . Processor::seconds($this->errorDelay) . "s: {$e->getMessage()}");
            $this->nextCancellationPoll = microtime(true) + $this->errorDelay;

            return;
        }

        foreach ($cancelled as $occurrenceId) {
            if ($this->cancellations->cancel($occurrenceId, 'cancelled from the API')) {
                $this->logger->info("Cancelling occurrence {$occurrenceId}.");
            }
        }
    }

    private function sendLogs(string $path, string $body): void
    {
        $batch = json_decode($body, true);
        $logs = is_array($batch) && is_array($batch['logs'] ?? null) ? $batch['logs'] : [];

        if (count($logs) <= self::MAX_LOGS_PER_REQUEST) {
            $this->client->post($path, $body);

            return;
        }

        foreach (array_chunk($logs, self::MAX_LOGS_PER_REQUEST) as $part) {
            $this->client->post($path, Protocol::json(['logs' => $part, 'count' => count($part)] + $batch));
        }
    }

    private function registerAgain(): void
    {
        if ($this->register === null) {
            return;
        }

        try {
            ($this->register)();
        } catch (\Throwable $e) {
            $this->logger->warning("Could not register again with the worker gateway: {$e->getMessage()}");
        }
    }

    /** Waits, returning early when the worker starts stopping. */
    private function pause(float $seconds): void
    {
        $until = microtime(true) + $seconds;

        while (($left = $until - microtime(true)) > 0 && !$this->stopping && !$this->processor()->stopRequested()) {
            usleep((int) (min($left, 0.1) * 1_000_000));
        }
    }

    private static function intValue(mixed $value): int
    {
        if (is_int($value)) {
            return max(0, $value);
        }

        if (is_string($value) && ctype_digit(trim($value))) {
            return (int) trim($value);
        }

        return 0;
    }
}
