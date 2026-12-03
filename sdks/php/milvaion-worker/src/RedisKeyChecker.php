<?php

declare(strict_types=1);

namespace Milvasoft\Milvaion\Worker;

use Psr\Log\LoggerInterface;

/**
 * Asks Redis whether keys exist, over its own connection: the cancellation connection is a pub/sub
 * subscriber, which cannot run other commands. Connects when first used and again after a failure.
 * Needs no Redis extension.
 *
 * @internal
 */
final class RedisKeyChecker
{
    /** @var resource|null */
    private $socket = null;

    public function __construct(
        private readonly string $url,
        private readonly float $timeout,
        private readonly LoggerInterface $logger,
    ) {
    }

    /**
     * Whether every key exists, or null when Redis cannot be asked.
     *
     * @param list<string> $keys
     */
    public function allExist(array $keys): ?bool
    {
        if ($keys === []) {
            return true;
        }

        try {
            if ($this->socket === null) {
                $this->connect();
            }

            $count = $this->command(['EXISTS', ...$keys]);
        } catch (\Throwable $e) {
            $this->logger->debug('Could not check the worker keys in Redis: ' . $e->getMessage());
            $this->close();

            return null;
        }

        return is_int($count) ? $count >= count($keys) : null;
    }

    public function close(): void
    {
        if ($this->socket !== null) {
            @fclose($this->socket);
            $this->socket = null;
        }
    }

    private function connect(): void
    {
        $parts = parse_url($this->url);

        if ($parts === false || !isset($parts['host'])) {
            throw new \InvalidArgumentException('Invalid Redis URL.');
        }

        $scheme = ($parts['scheme'] ?? 'redis') === 'rediss' ? 'tls' : 'tcp';
        $address = sprintf('%s://%s:%d', $scheme, $parts['host'], $parts['port'] ?? 6379);
        $socket = @stream_socket_client($address, $errno, $error, $this->timeout);

        if ($socket === false) {
            throw new \RuntimeException("Could not connect to Redis: {$error}");
        }

        stream_set_timeout($socket, (int) max(1, ceil($this->timeout)));
        $this->socket = $socket;

        $password = isset($parts['pass']) ? rawurldecode($parts['pass']) : null;
        $user = isset($parts['user']) && $parts['user'] !== '' ? rawurldecode($parts['user']) : null;

        if ($password !== null && $password !== '') {
            $this->command($user !== null ? ['AUTH', $user, $password] : ['AUTH', $password]);
        }

        // The keys live in the database of the URL path (redis://host:6379/2), 0 by default.
        $database = trim($parts['path'] ?? '', '/');

        if ($database !== '' && ctype_digit($database) && (int) $database !== 0) {
            $this->command(['SELECT', $database]);
        }
    }

    /**
     * Sends a command and reads its reply: a status or an integer. An error reply throws.
     *
     * @param list<string> $args
     */
    private function command(array $args): string|int
    {
        $payload = '*' . count($args) . "\r\n";

        foreach ($args as $arg) {
            $payload .= '$' . strlen($arg) . "\r\n" . $arg . "\r\n";
        }

        for ($written = 0; $written < strlen($payload);) {
            $result = @fwrite($this->socket, substr($payload, $written));

            if ($result === false || $result === 0) {
                throw new \RuntimeException('Could not write to Redis.');
            }

            $written += $result;
        }

        $line = fgets($this->socket);

        if ($line === false) {
            throw new \RuntimeException('Redis did not answer.');
        }

        $line = rtrim($line, "\r\n");

        return match ($line[0] ?? '') {
            '+' => substr($line, 1),
            ':' => (int) substr($line, 1),
            '-' => throw new \RuntimeException('Redis answered with an error: ' . substr($line, 1)),
            default => throw new \RuntimeException('Unexpected answer from Redis.'),
        };
    }
}
