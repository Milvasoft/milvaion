<?php

declare(strict_types=1);

namespace Milvasoft\Milvaion\Worker\Http;

use Milvasoft\Milvaion\Worker\HttpOptions;
use Milvasoft\Milvaion\Worker\Protocol;
use Milvasoft\Milvaion\Worker\Worker;
use Psr\Log\LoggerInterface;

/**
 * Talks to {baseUrl}/api/v1/worker-gateway (docs/portaldocs/37-worker-gateway.md). The API key
 * goes in the X-ApiKey header and never into a log line or an exception message.
 *
 * @internal
 */
final class GatewayClient
{
    public const PATH = '/api/v1/worker-gateway/';

    public const SETTLE_ACK = 0;
    public const SETTLE_REQUEUE = 1;
    public const SETTLE_RETRY = 2;
    public const SETTLE_DEAD_LETTER = 3;

    /** Attempts of a settle request whose failure is transient. */
    private const SETTLE_ATTEMPTS = 3;

    /** Seconds before the n-th repeat of a failed request is n times this. */
    public float $retryDelay = 1.0;

    public function __construct(
        private readonly HttpOptions $options,
        private readonly string $workerId,
        private readonly HttpClient $http,
        private readonly LoggerInterface $logger,
        private readonly ?string $instanceId = null,
    ) {
    }

    public function baseUrl(): string
    {
        return $this->options->baseUrl;
    }

    public function ping(): void
    {
        $this->send('GET', 'ping', null, 0);
    }

    /** POSTs a worker message (registration, heartbeat, status update, log batch) as it is. */
    public function post(string $path, string $body): void
    {
        $this->send('POST', $path, $body, 0);
    }

    /** The path a message of a RabbitMQ queue goes to, or null if the gateway has none for it. */
    public function pathOf(string $queue): ?string
    {
        return match ($queue) {
            Protocol::QUEUE_WORKER_REGISTRATION => 'register',
            Protocol::QUEUE_WORKER_HEARTBEAT => 'heartbeat',
            Protocol::QUEUE_STATUS_UPDATES => 'status',
            Protocol::QUEUE_WORKER_LOGS => 'logs?workerId=' . rawurlencode($this->workerId),
            default => null,
        };
    }

    /**
     * Long poll for jobs: waits up to $waitSeconds (default leaseWait) for one.
     *
     * @param list<string> $excludedJobTypes
     * @return array<string, mixed> The answer: leaseSeconds and jobs.
     */
    public function lease(int $maxJobs, array $excludedJobTypes = [], ?int $waitSeconds = null): array
    {
        $wait = max(0, min(HttpOptions::MAX_WAIT_SECONDS, $waitSeconds ?? $this->options->leaseWait));
        $body = [
            'workerId' => $this->workerId,
            'maxJobs' => $maxJobs,
            'waitSeconds' => $wait,
            'excludedJobTypes' => $excludedJobTypes,
        ];

        // The API records the instance as the holder of the leases, and refuses settlements and
        // status updates of another instance once the lease has moved on.
        if ($this->instanceId !== null) {
            $body['instanceId'] = $this->instanceId;
        }

        return $this->postJson('lease', $body, $wait);
    }

    /**
     * Renews leases. Older APIs throw GatewayException with status 409 when a lease is not held any more.
     *
     * @param list<array{id: int, leaseId: string}> $leases
     * @return array{renewed: int, lost: list<int>} How many leases were renewed, and the message ids
     *         whose lease is not held any more (another instance may have taken them over).
     */
    public function renew(array $leases): array
    {
        $answer = $this->postJson('renew', ['workerId' => $this->workerId, 'leases' => $leases], 0);
        $renewed = self::property($answer, 'renewed');
        $lost = self::property($answer, 'lost');
        $ids = [];

        foreach (is_array($lost) ? $lost : [] as $id) {
            if (is_numeric($id)) {
                $ids[] = (int) $id;
            }
        }

        return ['renewed' => is_numeric($renewed) ? (int) $renewed : 0, 'lost' => $ids];
    }

    /**
     * Settles a job. Returns false if its lease is not held any more (409): the job is delivered again.
     *
     * @param array<string, mixed> $request id, leaseId, settlement and the settlement's fields.
     */
    public function settle(array $request): bool
    {
        $body = Protocol::json(['workerId' => $this->workerId] + $request);

        for ($attempt = 1; ; $attempt++) {
            try {
                $this->send('POST', 'settle', $body, 0);

                return true;
            } catch (GatewayException $e) {
                if ($e->status === 409) {
                    return false;
                }

                if ($attempt >= self::SETTLE_ATTEMPTS || !$e->isTransient()) {
                    throw $e;
                }

                $this->logger->debug("Settling failed (attempt {$attempt}/" . self::SETTLE_ATTEMPTS . "): {$e->getMessage()}");
                usleep((int) ($this->retryDelay * $attempt * 1_000_000));
            }
        }
    }

    /**
     * Asks which of the given occurrences were cancelled, waiting up to $waitSeconds for one.
     *
     * @param list<string> $occurrenceIds
     * @return list<string>
     */
    public function cancellations(array $occurrenceIds, int $waitSeconds): array
    {
        $answer = $this->postJson('cancellations', [
            'workerId' => $this->workerId,
            'occurrenceIds' => $occurrenceIds,
            'waitSeconds' => $waitSeconds,
        ], $waitSeconds);

        $ids = self::property($answer, 'occurrenceIds');

        return is_array($ids) ? array_values(array_map('strval', array_filter($ids, 'is_string'))) : [];
    }

    /**
     * @param array<string, mixed> $body
     * @return array<string, mixed>
     */
    private function postJson(string $path, array $body, float $wait): array
    {
        $content = $this->send('POST', $path, Protocol::json($body), $wait);

        if (trim($content) === '') {
            return [];
        }

        $value = json_decode($content, true);

        if (!is_array($value)) {
            throw new GatewayException("The worker gateway answered {$path} with a body that is not JSON.");
        }

        return $value;
    }

    /** Sends a request and returns the body of a 2xx answer; throws GatewayException otherwise. */
    private function send(string $method, string $path, ?string $body, float $wait): string
    {
        $name = explode('?', $path, 2)[0];
        $headers = [
            'X-ApiKey' => $this->options->apiKey,
            'Accept' => 'application/json',
            'User-Agent' => 'milvaion-worker-php/' . Worker::SDK_VERSION,
        ];

        if ($body !== null) {
            $headers['Content-Type'] = 'application/json; charset=utf-8';
        }

        try {
            $response = $this->http->request($method, $this->options->baseUrl . self::PATH . $path, $headers, $body, $wait + $this->options->requestTimeout);
        } catch (\Throwable $e) {
            throw new GatewayException("The worker gateway did not answer {$name}: {$e->getMessage()}", 0, $e);
        }

        if ($response->status < 200 || $response->status >= 300) {
            $message = self::message($response->body);

            throw new GatewayException("The worker gateway answered {$response->status} to {$name}" . ($message !== '' ? ": {$message}" : '.'), $response->status);
        }

        return $response->body;
    }

    /**
     * Reads a property case-insensitively, as the API's JSON settings do.
     *
     * @param array<mixed> $value
     */
    public static function property(array $value, string $name): mixed
    {
        if (array_key_exists($name, $value)) {
            return $value[$name];
        }

        foreach ($value as $key => $item) {
            if (is_string($key) && strcasecmp($key, $name) === 0) {
                return $item;
            }
        }

        return null;
    }

    private static function message(string $body): string
    {
        $value = json_decode($body, true);
        $message = is_array($value) ? self::property($value, 'message') : null;

        return is_string($message) ? $message : '';
    }
}
