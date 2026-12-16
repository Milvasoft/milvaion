<?php

declare(strict_types=1);

namespace Milvasoft\Milvaion\Worker;

/**
 * The durable calls of one run of an occurrence: replays what earlier runs recorded, records what
 * this run does, and suspends the occurrence when it has to wait.
 *
 * Durable calls are numbered in the order the code makes them. On a replay the call at a position
 * must be the same kind and name as the one recorded there, or the run fails permanently.
 * See docs/githubdocs/WORKER-PROTOCOL.md, "Durable execution".
 *
 * A checkpoint is kept as an array with the keys seq, kind, name, result, until, correlation, done,
 * timedOut, createdAt and doneAt; the times are Unix timestamps (float) or null.
 *
 * @internal
 */
final class DurableRuntime
{
    /** The protocol version this SDK speaks. A durable state of a later version is refused. */
    public const VERSION = 1;
    /** The longest result one step may record, as JSON. */
    public const MAX_RESULT_LENGTH = 262144;
    /** The most durable calls one occurrence may make. */
    public const MAX_CHECKPOINTS = 1000;
    /** Sleeps up to this many seconds wait in the worker; longer ones suspend the occurrence. */
    public const INLINE_SLEEP_LIMIT = 10.0;

    public const KIND_STEP = 0;
    public const KIND_SLEEP = 1;
    public const KIND_EVENT = 2;

    /** How often the occurrence was resumed before this run: 0 for the first run. */
    public readonly int $resume;

    /** @var array<int, array<string, mixed>> what earlier runs recorded, and what this one did, by position */
    private array $history = [];
    /** @var list<array<string, mixed>> checkpoints this run recorded or finished */
    private array $recorded = [];
    private int $next = 0;
    private bool $busy = false;
    /** @var array{until: float, waitSeq: ?int}|null */
    private ?array $suspension = null;
    private readonly \Closure $clock;
    private readonly \Closure $wait;

    /**
     * @param array{version: int, resume: int, checkpoints: list<array<string, mixed>>}|null $state From state(); null for the first run.
     * @param (\Closure(array<string, mixed>): void)|null $publish Reports a finished checkpoint (wire form) to the API right away.
     * @param (\Closure(): float)|null $clock The current time as a Unix timestamp; for tests.
     * @param (\Closure(float): void)|null $wait Waits the given seconds in the worker, for a short sleep.
     */
    public function __construct(?array $state, private readonly ?\Closure $publish = null, ?\Closure $clock = null, ?\Closure $wait = null)
    {
        if ($state !== null && $state['version'] > self::VERSION) {
            throw new PermanentJobException("The occurrence was suspended with durable protocol version {$state['version']}, and this worker speaks version "
                . self::VERSION . '. Upgrade the worker SDK.');
        }

        foreach ($state['checkpoints'] ?? [] as $checkpoint) {
            $this->history[$checkpoint['seq']] = $checkpoint;
        }

        $this->resume = $state['resume'] ?? 0;
        $this->clock = $clock ?? static fn (): float => microtime(true);
        $this->wait = $wait ?? static function (float $seconds): void {
            if ($seconds > 0) {
                usleep((int) ($seconds * 1_000_000));
            }
        };
    }

    /**
     * Runs $fn once and records its result as JSON. On a later run of the same occurrence it returns
     * the recorded result without running $fn. Either way the value is what the JSON reads back as
     * (objects become arrays), so the code sees the same value on every run.
     */
    public function step(string $name, callable $fn): mixed
    {
        self::validateName($name, 'step');
        $this->enter();

        try {
            $seq = $this->next;
            $recorded = $this->history[$seq] ?? null;

            if ($recorded !== null) {
                $this->expect($recorded, self::KIND_STEP, $name, $seq);

                if ($recorded['done']) {
                    $this->next++;

                    return self::decodeResult($recorded['result'], "The recorded result of step '{$name}' (position {$seq})");
                }
            }

            $this->checkRoom($seq);

            $startedAt = $this->now();
            $value = $fn();

            try {
                $json = Protocol::json($value);
            } catch (\JsonException $e) {
                throw new PermanentJobException("The result of step '{$name}' cannot be recorded as JSON: {$e->getMessage()}", 0, $e);
            }

            $length = self::length($json);

            if ($length > self::MAX_RESULT_LENGTH) {
                throw new PermanentJobException("The result of step '{$name}' is {$length} characters as JSON; a step may record at most " . self::MAX_RESULT_LENGTH
                    . '. Store large data elsewhere (files, the key/value store) and return a reference.');
            }

            $this->next++;
            $this->record(self::checkpoint($seq, self::KIND_STEP, $name, result: $json, done: true, createdAt: $startedAt, doneAt: $this->now()), true);

            return self::decodeResult($json, "The result of step '{$name}'");
        } finally {
            $this->busy = false;
        }
    }

    /**
     * Waits. A sleep of 10 seconds or less waits in the worker; a longer one suspends the occurrence
     * until the time is reached.
     */
    public function sleep(float $seconds): void
    {
        if ($seconds < 0) {
            throw new \InvalidArgumentException('A sleep cannot be negative.');
        }

        $this->enter();

        try {
            $seq = $this->next;
            $now = $this->now();
            $recorded = $this->history[$seq] ?? null;

            if ($recorded !== null) {
                $this->expect($recorded, self::KIND_SLEEP, 'sleep', $seq);

                if ($recorded['done'] || $recorded['until'] === null || $recorded['until'] <= $now) {
                    $this->next++;

                    if (!$recorded['done']) {
                        $this->record(self::finished($recorded, $now), true);
                    }

                    return;
                }

                // Sent again before the timer was due, for example after a crash: wait for the rest of it.
                $this->suspend($recorded['until'], null, 'Sleeping until ' . Protocol::time($recorded['until']) . '.');
            }

            $this->checkRoom($seq);

            $until = $now + $seconds;

            if ($seconds <= self::INLINE_SLEEP_LIMIT) {
                ($this->wait)($seconds);

                $this->next++;
                $this->record(self::checkpoint($seq, self::KIND_SLEEP, 'sleep', until: $until, done: true, createdAt: $now, doneAt: $this->now()), true);

                return;
            }

            $this->record(self::checkpoint($seq, self::KIND_SLEEP, 'sleep', until: $until, createdAt: $now), false);
            $this->suspend($until, null, 'Sleeping until ' . Protocol::time($until) . '.');
        } finally {
            $this->busy = false;
        }
    }

    /**
     * Suspends the occurrence until an event with this name (and an accepted correlation) arrives or
     * the timeout passes.
     */
    public function waitForEvent(string $name, float $timeoutSeconds, ?string $correlation = null): DurableEvent
    {
        self::validateName($name, 'event');

        if ($timeoutSeconds <= 0) {
            throw new \InvalidArgumentException('The timeout must be positive.');
        }

        if ($correlation !== null && self::length($correlation) > 200) {
            throw new \InvalidArgumentException('A correlation is at most 200 characters.');
        }

        $this->enter();

        try {
            $seq = $this->next;
            $now = $this->now();
            $recorded = $this->history[$seq] ?? null;

            if ($recorded !== null) {
                $this->expect($recorded, self::KIND_EVENT, $name, $seq);

                if ($recorded['done']) {
                    $this->next++;

                    return new DurableEvent($name, !$recorded['timedOut'], $recorded['timedOut'] ? null : $recorded['result']);
                }

                if ($recorded['until'] === null || $recorded['until'] <= $now) {
                    $this->next++;

                    $timedOut = self::finished($recorded, $now);
                    $timedOut['timedOut'] = true;
                    $this->record($timedOut, true);

                    return new DurableEvent($name, false, null);
                }

                $this->suspend($recorded['until'], $seq, "Waiting for event '{$name}' until " . Protocol::time($recorded['until']) . '.');
            }

            $this->checkRoom($seq);

            $until = $now + $timeoutSeconds;

            $this->record(self::checkpoint($seq, self::KIND_EVENT, $name, until: $until, correlation: $correlation, createdAt: $now), false);
            $this->suspend($until, $seq, "Waiting for event '{$name}' until " . Protocol::time($until) . '.');
        } finally {
            $this->busy = false;
        }
    }

    /** @return array{until: float, waitSeq: ?int}|null Set once the code has to wait. */
    public function suspension(): ?array
    {
        return $this->suspension;
    }

    /**
     * The durable part of the Suspended status (without the job body), or null if the run did not suspend.
     *
     * @return array<string, mixed>|null
     */
    public function report(): ?array
    {
        if ($this->suspension === null) {
            return null;
        }

        $report = [
            'version' => self::VERSION,
            'checkpoints' => array_map(self::wire(...), $this->recorded),
            'suspendUntil' => Protocol::time($this->suspension['until']),
        ];

        if ($this->suspension['waitSeq'] !== null) {
            $report['waitSeq'] = $this->suspension['waitSeq'];
        }

        return $report;
    }

    /**
     * The durable state of a job body, or null when the body has none (the first run). Property
     * names are read case-insensitively.
     *
     * @param array<string, mixed> $job
     * @return array{version: int, resume: int, checkpoints: list<array<string, mixed>>}|null
     */
    public static function state(array $job): ?array
    {
        $durable = self::property($job, 'durable');

        if (!is_array($durable)) {
            return null;
        }

        $version = self::property($durable, 'version');
        $resume = self::property($durable, 'resume');
        $checkpoints = self::property($durable, 'checkpoints');

        return [
            'version' => is_numeric($version) ? (int) $version : self::VERSION,
            'resume' => is_numeric($resume) ? max(0, (int) $resume) : 0,
            'checkpoints' => array_values(array_filter(array_map(self::readCheckpoint(...), is_array($checkpoints) ? $checkpoints : []))),
        ];
    }

    /**
     * The resume of a job body: 0 for the first run.
     *
     * @param array<string, mixed> $job
     */
    public static function resumeOf(array $job): int
    {
        $durable = self::property($job, 'durable');
        $resume = is_array($durable) ? self::property($durable, 'resume') : null;

        return is_numeric($resume) ? max(0, (int) $resume) : 0;
    }

    /**
     * The job body as received, without its durable state: the API puts the current one in when it
     * resumes the occurrence. Decoded to objects so that empty objects stay objects.
     */
    public static function jobBody(string $body): ?object
    {
        try {
            $job = json_decode($body, false, 512, JSON_THROW_ON_ERROR);
        } catch (\JsonException) {
            return null;
        }

        if (!$job instanceof \stdClass) {
            return null;
        }

        foreach (array_keys(get_object_vars($job)) as $key) {
            if (strcasecmp((string) $key, 'durable') === 0) {
                unset($job->{$key});
            }
        }

        return $job;
    }

    /**
     * A checkpoint as it goes on the wire.
     *
     * @param array<string, mixed> $checkpoint
     * @return array<string, mixed>
     */
    public static function wire(array $checkpoint): array
    {
        $wire = ['seq' => $checkpoint['seq'], 'kind' => $checkpoint['kind'], 'name' => $checkpoint['name']];

        if ($checkpoint['result'] !== null) {
            $wire['result'] = $checkpoint['result'];
        }

        if ($checkpoint['until'] !== null) {
            $wire['until'] = Protocol::time($checkpoint['until']);
        }

        if ($checkpoint['correlation'] !== null) {
            $wire['correlation'] = $checkpoint['correlation'];
        }

        $wire['done'] = $checkpoint['done'];
        $wire['timedOut'] = $checkpoint['timedOut'];

        if ($checkpoint['createdAt'] !== null) {
            $wire['createdAt'] = Protocol::time($checkpoint['createdAt']);
        }

        if ($checkpoint['doneAt'] !== null) {
            $wire['doneAt'] = Protocol::time($checkpoint['doneAt']);
        }

        return $wire;
    }

    /**
     * @param array<string, mixed> $checkpoint
     */
    private function record(array $checkpoint, bool $publish): void
    {
        $this->history[$checkpoint['seq']] = $checkpoint;
        $this->recorded[] = $checkpoint;

        if ($publish && $this->publish !== null) {
            ($this->publish)(self::wire($checkpoint));
        }
    }

    private function suspend(float $until, ?int $waitSeq, string $reason): never
    {
        $this->suspension = ['until' => $until, 'waitSeq' => $waitSeq];

        throw new JobSuspendedException($until, $reason);
    }

    /**
     * Durable calls run one at a time, and none after the run suspended: code that swallowed the
     * suspension is told again. A durable call made inside a step's function is refused.
     */
    private function enter(): void
    {
        if ($this->suspension !== null) {
            throw new JobSuspendedException($this->suspension['until'], 'The occurrence is suspended; durable calls are not possible until it is resumed.');
        }

        if ($this->busy) {
            throw new \LogicException('Durable calls must not run in parallel or inside a step: finish each one before the next, so every replay makes them in the same order.');
        }

        $this->busy = true;
    }

    private function now(): float
    {
        return ($this->clock)();
    }

    private function checkRoom(int $seq): void
    {
        if ($seq >= self::MAX_CHECKPOINTS) {
            throw new PermanentJobException('An occurrence may make at most ' . self::MAX_CHECKPOINTS . ' durable calls. Split the work into several jobs or workflow steps.');
        }
    }

    private static function validateName(string $name, string $what): void
    {
        if (trim($name) === '') {
            throw new \InvalidArgumentException("A durable {$what} needs a name.");
        }

        if (self::length($name) > 100) {
            throw new \InvalidArgumentException("A durable {$what} name is at most 100 characters.");
        }
    }

    /** @param array<string, mixed> $recorded */
    private function expect(array $recorded, int $kind, string $name, int $seq): void
    {
        if ($recorded['kind'] === $kind && $recorded['name'] === $name) {
            return;
        }

        throw new NonDeterministicReplayException("Durable replay does not match at position {$seq}: the code called " . self::describe($kind, $name)
            . ', but the occurrence recorded ' . self::describe($recorded['kind'], $recorded['name']) . ' there. '
            . 'The code between durable calls must take the same path on every replay: read the clock, random numbers and outside data inside a step, '
            . 'and do not reorder, rename or remove steps of occurrences that are still suspended.');
    }

    private static function describe(int $kind, string $name): string
    {
        return match ($kind) {
            self::KIND_STEP => "step '{$name}'",
            self::KIND_SLEEP => 'a sleep',
            default => "a wait for event '{$name}'",
        };
    }

    private static function decodeResult(?string $json, string $what): mixed
    {
        if ($json === null || trim($json) === '') {
            return null;
        }

        try {
            return json_decode($json, true, 512, JSON_THROW_ON_ERROR);
        } catch (\JsonException $e) {
            throw new NonDeterministicReplayException("{$what} cannot be read back as JSON: {$e->getMessage()}", 0, $e);
        }
    }

    /**
     * @param array<string, mixed> $checkpoint
     * @return array<string, mixed>
     */
    private static function finished(array $checkpoint, float $now): array
    {
        $checkpoint['done'] = true;
        $checkpoint['doneAt'] = $now;

        return $checkpoint;
    }

    /** @return array<string, mixed> */
    private static function checkpoint(int $seq, int $kind, string $name, ?string $result = null, ?float $until = null, ?string $correlation = null,
        bool $done = false, bool $timedOut = false, ?float $createdAt = null, ?float $doneAt = null): array
    {
        return [
            'seq' => $seq,
            'kind' => $kind,
            'name' => $name,
            'result' => $result,
            'until' => $until,
            'correlation' => $correlation,
            'done' => $done,
            'timedOut' => $timedOut,
            'createdAt' => $createdAt,
            'doneAt' => $doneAt,
        ];
    }

    /** @return array<string, mixed>|null */
    private static function readCheckpoint(mixed $raw): ?array
    {
        if (!is_array($raw)) {
            return null;
        }

        $seq = self::property($raw, 'seq');
        $kind = self::property($raw, 'kind');
        $name = self::property($raw, 'name');

        if (!is_numeric($seq) || !is_numeric($kind) || !is_string($name)) {
            return null;
        }

        $result = self::property($raw, 'result');
        $correlation = self::property($raw, 'correlation');

        return self::checkpoint(
            (int) $seq,
            (int) $kind,
            $name,
            result: is_string($result) ? $result : ($result === null ? null : Protocol::json($result)),
            until: self::readTime(self::property($raw, 'until')),
            correlation: is_string($correlation) ? $correlation : null,
            done: self::property($raw, 'done') === true,
            timedOut: self::property($raw, 'timedOut') === true,
            createdAt: self::readTime(self::property($raw, 'createdAt')),
            doneAt: self::readTime(self::property($raw, 'doneAt')),
        );
    }

    /** An ISO 8601 time as a Unix timestamp; a time without an offset is UTC. */
    private static function readTime(mixed $value): ?float
    {
        if (!is_string($value) || trim($value) === '') {
            return null;
        }

        try {
            return (float) (new \DateTimeImmutable($value, new \DateTimeZone('UTC')))->format('U.u');
        } catch (\Exception) {
            return null;
        }
    }

    /**
     * A property of a JSON object, matched case-insensitively.
     *
     * @param array<array-key, mixed> $object
     */
    private static function property(array $object, string $name): mixed
    {
        if (array_key_exists($name, $object)) {
            return $object[$name];
        }

        foreach ($object as $key => $value) {
            if (is_string($key) && strcasecmp($key, $name) === 0) {
                return $value;
            }
        }

        return null;
    }

    /** Length in UTF-16 code units, as the API counts it; bytes when mbstring is missing. */
    private static function length(string $text): int
    {
        return function_exists('mb_convert_encoding') ? intdiv(strlen((string) mb_convert_encoding($text, 'UTF-16LE', 'UTF-8')), 2) : strlen($text);
    }
}
