<?php

declare(strict_types=1);

namespace Milvasoft\Milvaion\Worker;

/**
 * Settings of the HTTP transport (WorkerOptions transport "http"): the API's worker gateway in
 * PostgreSQL-only mode. See docs/portaldocs/37-worker-gateway.md in the repository.
 *
 * The API key is never logged and is left out of var_dump() and print_r().
 */
final class HttpOptions
{
    /** The longest a long poll may wait, in seconds. */
    public const MAX_WAIT_SECONDS = 30;

    /** Address of the API with its base path, without a trailing slash. */
    public readonly string $baseUrl;
    public readonly string $apiKey;
    /** Timeout of one request in seconds, on top of the time a long poll waits. */
    public readonly float $requestTimeout;
    /** How long a request for jobs waits for one, in whole seconds (0 to 30). */
    public readonly int $leaseWait;
    /** How often the API is asked whether the running job was cancelled, in seconds. */
    public readonly float $cancellationPollInterval;

    /**
     * @param string|null $baseUrl Address of the API, with its base path if it has one, e.g.
     *        "https://milvaion.example.com". Required when the transport is "http".
     * @param string|null $apiKey API key with the WorkerGateway.Connect permission, sent in the
     *        X-ApiKey header. Required when the transport is "http".
     * @param float $requestTimeout Timeout of one request in seconds, on top of the time a long poll waits. At least 1.
     * @param float $leaseWait How long a request for jobs waits for one, in seconds (at most 30).
     * @param float $cancellationPollInterval How often the API is asked whether the running job was
     *        cancelled, in seconds. A PHP worker cannot keep a long poll open while a job runs.
     */
    public function __construct(
        ?string $baseUrl = null,
        #[\SensitiveParameter] ?string $apiKey = null,
        float $requestTimeout = 30,
        float $leaseWait = 20,
        float $cancellationPollInterval = 2,
    ) {
        $this->baseUrl = rtrim(trim($baseUrl ?? ''), '/');
        $this->apiKey = trim($apiKey ?? '');
        $this->requestTimeout = max(1.0, $requestTimeout);
        $this->leaseWait = (int) min(self::MAX_WAIT_SECONDS, max(0.0, $leaseWait));
        $this->cancellationPollInterval = max(0.1, $cancellationPollInterval);
    }

    /** Throws if the settings cannot be used. Called when the transport is "http". */
    public function validate(): void
    {
        $parts = parse_url($this->baseUrl);
        $scheme = strtolower((string) ($parts['scheme'] ?? ''));

        if ($parts === false || !in_array($scheme, ['http', 'https'], true) || ($parts['host'] ?? '') === '') {
            throw new \InvalidArgumentException('http baseUrl must be the http(s) address of the Milvaion API');
        }

        if (isset($parts['query']) || isset($parts['fragment'])) {
            throw new \InvalidArgumentException('http baseUrl must not have a query or a fragment');
        }

        if ($this->apiKey === '') {
            throw new \InvalidArgumentException('http apiKey is required');
        }

        if (strpbrk($this->apiKey, "\r\n\0") !== false) {
            throw new \InvalidArgumentException('http apiKey must not contain line breaks');
        }
    }

    /** @return array<string, mixed> */
    public function __debugInfo(): array
    {
        return [
            'baseUrl' => $this->baseUrl,
            'apiKey' => $this->apiKey === '' ? '' : '***',
            'requestTimeout' => $this->requestTimeout,
            'leaseWait' => $this->leaseWait,
            'cancellationPollInterval' => $this->cancellationPollInterval,
        ];
    }

    /**
     * Reads MILVAION_HTTP_BASE_URL (or MILVAION_BASE_URL), MILVAION_HTTP_API_KEY (or
     * MILVAION_API_KEY), MILVAION_HTTP_REQUEST_TIMEOUT_SECONDS, MILVAION_HTTP_LEASE_WAIT_SECONDS
     * and MILVAION_HTTP_CANCELLATION_POLL_SECONDS. Named arguments win over the environment.
     *
     * @param array<string, string>|null $env Defaults to getenv().
     */
    public static function fromEnv(?array $env = null, mixed ...$overrides): self
    {
        $env ??= getenv();
        $get = static fn (string $key): string => trim((string) ($env[$key] ?? ''));
        $args = [];

        $baseUrl = $get('MILVAION_HTTP_BASE_URL') ?: $get('MILVAION_BASE_URL');
        $apiKey = $get('MILVAION_HTTP_API_KEY') ?: $get('MILVAION_API_KEY');

        if ($baseUrl !== '') {
            $args['baseUrl'] = $baseUrl;
        }

        if ($apiKey !== '') {
            $args['apiKey'] = $apiKey;
        }

        $numbers = [
            'MILVAION_HTTP_REQUEST_TIMEOUT_SECONDS' => 'requestTimeout',
            'MILVAION_HTTP_LEASE_WAIT_SECONDS' => 'leaseWait',
            'MILVAION_HTTP_CANCELLATION_POLL_SECONDS' => 'cancellationPollInterval',
        ];

        foreach ($numbers as $key => $name) {
            $value = $get($key);

            if ($value === '') {
                continue;
            }

            if (!is_numeric($value)) {
                throw new \InvalidArgumentException("{$key} must be a number, got '{$value}'");
            }

            $args[$name] = (float) $value;
        }

        return new self(...array_merge($args, $overrides));
    }
}
