<?php

declare(strict_types=1);

namespace Milvasoft\Milvaion\Worker;

/** Abort handles of the jobs running in this process, keyed by occurrence id. @internal */
final class CancellationRegistry
{
    /** @var array<string, Abort> */
    private array $running = [];

    public function register(string $occurrenceId, Abort $abort): void
    {
        $this->running[strtolower($occurrenceId)] = $abort;
    }

    public function unregister(string $occurrenceId): void
    {
        unset($this->running[strtolower($occurrenceId)]);
    }

    /**
     * Occurrence ids of the jobs running in this process (lowercase).
     *
     * @return list<string>
     */
    public function ids(): array
    {
        return array_map('strval', array_keys($this->running));
    }

    /** Returns false when the job is not running in this process. */
    public function cancel(string $occurrenceId, ?string $reason = null): bool
    {
        $abort = $this->running[strtolower($occurrenceId)] ?? null;

        if ($abort === null) {
            return false;
        }

        $abort->trigger(AbortReason::Cancelled, $reason ? "Job was cancelled: {$reason}" : 'Job was cancelled.');

        return true;
    }

    /** Aborts one running job for the given reason. Returns false when the job is not running in this process. */
    public function abort(string $occurrenceId, AbortReason $reason, string $message): bool
    {
        $abort = $this->running[strtolower($occurrenceId)] ?? null;

        return $abort !== null && $abort->trigger($reason, $message);
    }

    public function abortAll(AbortReason $reason, string $message): void
    {
        foreach ($this->running as $abort) {
            $abort->trigger($reason, $message);
        }
    }
}
