<?php

declare(strict_types=1);

namespace Milvasoft\Milvaion\Worker;

/** What a job handler receives. */
final class JobContext
{
    private mixed $data = null;
    private bool $parsed = false;

    /**
     * @param array<string, mixed> $job
     * @param \Closure(array<string, mixed>): void $sink
     * @param \Closure(): void $tick Runs the worker's housekeeping when signals are not available.
     * @internal
     */
    public function __construct(
        public readonly string $occurrenceId,
        public readonly array $job,
        public readonly int $retryCount,
        public readonly string $instanceId,
        private readonly Abort $abort,
        private readonly \Closure $sink,
        private readonly \Closure $tick,
        private readonly ?DurableRuntime $durable = null,
    ) {
    }

    public function jobId(): string
    {
        return (string) $this->job['id'];
    }

    /** The name the job is registered under (JobNameInWorker). */
    public function jobName(): string
    {
        return (string) $this->job['jobNameInWorker'];
    }

    /** Job data as the raw JSON string, or null. */
    public function rawData(): ?string
    {
        $data = $this->job['jobData'] ?? null;

        return $data === null ? null : (string) $data;
    }

    /**
     * Job data decoded to arrays, or null when the job has none. Invalid JSON fails the job permanently.
     */
    public function data(): mixed
    {
        if (!$this->parsed) {
            $raw = trim($this->rawData() ?? '');

            try {
                $this->data = $raw === '' ? null : json_decode($raw, true, 512, JSON_THROW_ON_ERROR);
            } catch (\JsonException $e) {
                throw new PermanentJobException('Job data is not valid JSON.', 0, $e);
            }

            $this->parsed = true;
        }

        return $this->data;
    }

    /**
     * True once the job has been cancelled, has timed out or the worker is shutting down.
     *
     * With ext-pcntl the job is interrupted automatically; without it, long jobs should call this
     * (or throwIfAborted) regularly so cancellation and timeouts take effect.
     */
    public function isAborted(): bool
    {
        ($this->tick)();

        return $this->abort->reason !== null;
    }

    public function abortReason(): ?AbortReason
    {
        return $this->abort->reason;
    }

    /** Throws JobAbortedException if the job has been aborted. */
    public function throwIfAborted(): void
    {
        ($this->tick)();

        if ($this->abort->reason !== null) {
            throw new JobAbortedException($this->abort->reason, $this->abort->message);
        }
    }

    /**
     * Durable step: runs $fn once and records its result. When the occurrence is resumed after a
     * suspension, the job runs again from the start and a finished step returns its recorded
     * result without running $fn again.
     *
     * The result is stored as JSON (at most 262144 characters) and returned as it reads back from
     * JSON, objects as arrays, on the first run as on a replay. Do not make durable calls inside $fn.
     */
    public function step(string $name, callable $fn): mixed
    {
        $runtime = $this->durableRuntime();
        $this->throwIfAborted();

        return $runtime->step($name, $fn);
    }

    /**
     * Durable sleep. Up to 10 seconds waits in the worker; a longer sleep suspends the occurrence
     * (JobSuspendedException, which the handler must not catch) and frees the worker. The API
     * resumes the occurrence when the time is reached.
     */
    public function sleep(float $seconds): void
    {
        $runtime = $this->durableRuntime();
        $this->throwIfAborted();

        $runtime->sleep($seconds);
    }

    /**
     * Suspends the occurrence until an event with this name arrives (POST /workflows/events) or
     * the timeout passes, and frees the worker meanwhile. With $correlation only an event with that
     * correlation counts. Returns the event, or one with received = false after a timeout.
     */
    public function waitForEvent(string $name, float $timeoutSeconds, ?string $correlation = null): DurableEvent
    {
        $runtime = $this->durableRuntime();
        $this->throwIfAborted();

        return $runtime->waitForEvent($name, $timeoutSeconds, $correlation);
    }

    /** How often the occurrence was resumed before this run: 0 for the first run. */
    public function resumeCount(): int
    {
        return $this->durable?->resume ?? DurableRuntime::resumeOf($this->job);
    }

    private function durableRuntime(): DurableRuntime
    {
        return $this->durable ?? throw new \LogicException('Durable calls are only possible in a job the worker runs.');
    }

    /** Writes an Information entry to the occurrence log. @param array<string, mixed>|null $data */
    public function log(string $message, ?array $data = null): void
    {
        $this->write('Information', $message, $data);
    }

    /** @param array<string, mixed>|null $data */
    public function debug(string $message, ?array $data = null): void
    {
        $this->write('Debug', $message, $data);
    }

    /** @param array<string, mixed>|null $data */
    public function warn(string $message, ?array $data = null): void
    {
        $this->write('Warning', $message, $data);
    }

    /** Writes an Error entry, with the details of $error when given. @param array<string, mixed>|null $data */
    public function error(string $message, ?\Throwable $error = null, ?array $data = null): void
    {
        $details = $data ?? [];
        $type = null;

        if ($error !== null) {
            $type = $error::class;
            $details['ExceptionType'] = $type;
            $details['StackTrace'] = Errors::format($error);
            $details['InnerException'] = $error->getPrevious()?->getMessage();
        }

        $this->write('Error', $message, $details, 'UserDefined', $type);
    }

    /** @param array<string, mixed>|null $data */
    private function write(string $level, string $message, ?array $data, string $category = 'UserCode', ?string $exceptionType = null): void
    {
        ($this->sink)(self::entry($level, $message, $data, $category, $exceptionType));
        ($this->tick)();
    }

    /**
     * @param array<string, mixed>|null $data
     * @return array<string, mixed>
     * @internal
     */
    public static function entry(string $level, string $message, ?array $data, string $category, ?string $exceptionType = null): array
    {
        return [
            'timestamp' => Protocol::now(),
            'level' => $level,
            'message' => $message,
            'data' => $data === null ? null : (object) $data,
            'category' => $category,
            'exceptionType' => $exceptionType,
        ];
    }
}
