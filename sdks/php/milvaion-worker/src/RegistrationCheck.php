<?php

declare(strict_types=1);

namespace Milvasoft\Milvaion\Worker;

use Psr\Log\LoggerInterface;

/**
 * Registers the worker again when the scheduler has forgotten it (RabbitMQ transport).
 *
 * Over RabbitMQ a heartbeat gets no answer, and the API drops heartbeats of instances it does not
 * know. An instance is forgotten when Redis loses its data, or when the API removes it after its
 * heartbeats stopped for a while (a long broker outage); it then never came back until it was
 * restarted. After its heartbeats, at most once every max(10, heartbeatInterval) seconds, the worker
 * checks the keys the API's worker store writes and registers again when one is gone. The worker
 * key matters too: a heartbeat recreates the instance key, but not the worker's job types and
 * limits, which only a registration carries.
 *
 * @internal
 */
final class RegistrationCheck
{
    private float $next;

    /**
     * @param \Closure(list<string>): ?bool $keysExist Whether every key exists; null when Redis cannot be asked (the check is skipped).
     * @param \Closure(): void $register Sends the registration again.
     */
    public function __construct(
        private readonly WorkerOptions $options,
        private readonly \Closure $keysExist,
        private readonly \Closure $register,
        private readonly LoggerInterface $logger,
        ?float $now = null,
    ) {
        // The first check waits one interval, so the API has processed the registration sent at startup.
        $this->next = ($now ?? microtime(true)) + $this->interval();
    }

    public function interval(): float
    {
        return max(10.0, $this->options->heartbeatInterval);
    }

    /**
     * The worker key and the instance key the API's worker store writes.
     *
     * @return list<string>
     */
    public function keys(): array
    {
        $worker = "{$this->options->redisKeyPrefix}workers:{$this->options->workerId}";

        return [$worker, "{$worker}:instances:{$this->options->instanceId}"];
    }

    /** Called after the heartbeats were sent. Returns true when it registered again. */
    public function afterHeartbeat(?float $now = null): bool
    {
        $now ??= microtime(true);

        if ($now < $this->next) {
            return false;
        }

        $this->next = $now + $this->interval();

        try {
            $exist = ($this->keysExist)($this->keys());
        } catch (\Throwable $e) {
            $this->logger->debug('Could not check whether the scheduler knows this worker: ' . $e->getMessage());

            return false;
        }

        if ($exist !== false) {
            return false;
        }

        $this->logger->warning("The scheduler does not know worker instance {$this->options->instanceId} any more. Registering again.");

        try {
            ($this->register)();
        } catch (\Throwable $e) {
            $this->logger->warning('Could not register again: ' . $e->getMessage());

            return false;
        }

        return true;
    }
}
