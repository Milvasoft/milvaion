<?php

declare(strict_types=1);

namespace Milvasoft\Milvaion\Worker;

use Psr\Log\LoggerInterface;

/**
 * Runs job deliveries and reports their progress to the API, following the worker protocol.
 *
 * PHP runs one job at a time. With ext-pcntl the job runs in a forked child, and this process keeps
 * the heartbeats going, watches for cancellation and the timeout, and kills the child to stop it.
 * Without it, the job runs in this process and tick() does that work whenever the job calls into
 * its context.
 *
 * @internal
 */
final class Processor
{
    /** Marks a failure that is not retried, in the status as well as in the DLQ message: the workflow engine recognises it by this. */
    private const PERMANENT_PREFIX = '[PERMANENT FAILURE] ';

    private const GUID = '/^[0-9a-f]{8}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{12}$/i';

    /** Runs connection-level housekeeping (Redis polling, AMQP heartbeats). */
    public ?\Closure $housekeeping = null;
    /** Sleeps for the given seconds; returns true if the worker started stopping meanwhile. */
    public \Closure $sleep;
    /** Run each job in a forked child process (needs ext-pcntl and ext-posix). */
    public bool $isolate = false;
    /** Job processes end by SIGKILL even when the handler calls exit(), so no destructor runs (Kafka). */
    public bool $noDestructorsInChild = false;

    private ?float $stopRequestedAt = null;
    private int $running = 0;
    private ?float $lastTick = null;
    private ?float $lastFlush = null;
    private bool $inTick = false;

    /** @var array{run: JobRun, abort: Abort, deadline: ?float, nextBeat: ?float}|null */
    private ?array $current = null;
    /** @var array<string, array{run: JobRun, due: float, next: float}> occurrences waiting for their next attempt */
    private array $waiting = [];

    /** @param array<string, ResolvedJob> $jobs keyed by lowercase name */
    public function __construct(
        private readonly WorkerOptions $options,
        private array $jobs,
        private readonly Publisher $publisher,
        private readonly LogBuffer $logs,
        private readonly CancellationRegistry $cancellations,
        private readonly LoggerInterface $logger,
    ) {
        $this->sleep = function (float $seconds): bool {
            $until = microtime(true) + $seconds;

            while (($left = $until - microtime(true)) > 0 && $this->stopRequestedAt === null) {
                usleep((int) (min($left, 0.2) * 1_000_000));

                if ($this->housekeeping !== null) {
                    ($this->housekeeping)();
                }
            }

            return $this->stopRequestedAt !== null;
        };
    }

    /** @param array<string, ResolvedJob> $jobs keyed by lowercase name */
    public function setJobs(array $jobs): void
    {
        $this->jobs = $jobs;
    }

    public function running(): int
    {
        return $this->running;
    }

    public function requestStop(): void
    {
        $this->stopRequestedAt ??= microtime(true);
    }

    public function stopRequested(): bool
    {
        return $this->stopRequestedAt !== null;
    }

    /**
     * @param ResolvedJob|null $consumer The consumer the delivery came from (RabbitMQ). Kafka has
     *        none: one topic carries every job type and retries go through Delivery::$scheduleRetry.
     */
    public function handle(Delivery $delivery, ?ResolvedJob $consumer = null): void
    {
        $this->running++;

        try {
            $this->process($delivery, $consumer);
        } catch (\Throwable $e) {
            $this->logger->error('Unexpected error while processing a job delivery: ' . $e->getMessage());
            $this->reject($delivery, 'unexpected error while processing the job: ' . $e->getMessage());
        } finally {
            $this->running--;
        }
    }

    private function process(Delivery $delivery, ?ResolvedJob $consumer): void
    {
        $job = self::parseJob($delivery->body);

        if ($job === null) {
            $source = $delivery->source ?? $consumer?->queue ?? 'the job queue';
            $this->logger->error("Received a message on {$source} that is not a valid job. Sending it to the dead letter queue.");
            $this->reject($delivery, 'the message is not a valid job');

            return;
        }

        $occurrenceId = self::parseOccurrenceId($delivery->headers, $delivery->correlationId);

        if ($occurrenceId === null) {
            $this->logger->error("Job {$job['id']} arrived without an occurrence id. Sending it to the dead letter queue.");
            $this->reject($delivery, 'the message has no occurrence id');

            return;
        }

        $run = $this->newRun($job, $occurrenceId, self::parseRetryCount($delivery->headers));

        if ($delivery->redelivered) {
            $this->logger->warning("Job {$run->jobId()} (occurrence {$occurrenceId}) was redelivered; the previous attempt may have crashed.");
            $run->status(JobStatus::Running, start: microtime(true));
            $run->log('Warning', '⚠️ Job redelivered - previous execution may have crashed or timed out. Re-executing from the beginning.',
                ['Reason' => 'RabbitMQ redelivery detected', 'WorkerId' => $this->options->instanceId], 'Redelivery');
        }

        $abort = new Abort();
        $this->cancellations->register($occurrenceId, $abort);

        try {
            $this->execute($delivery, $consumer, $run, $abort);
        } finally {
            $this->cancellations->unregister($occurrenceId);
        }
    }

    /** @param array<string, mixed> $job */
    public function newRun(array $job, string $occurrenceId, int $retryCount): JobRun
    {
        return new JobRun($job, $occurrenceId, $retryCount, $this->options, $this->publisher, $this->logs, $this->logger);
    }

    private function execute(Delivery $delivery, ?ResolvedJob $consumer, JobRun $run, Abort $abort): void
    {
        $start = microtime(true);

        $run->status(JobStatus::Running, start: $start);
        $run->flushLogs();

        $registered = $this->jobs[strtolower($run->jobName())] ?? null;

        if ($registered === null) {
            $exception = 'No IJob implementation registered for type: ' . $run->jobName();
            $this->logger->error($exception);
            $run->status(JobStatus::Failed, end: microtime(true), exception: self::PERMANENT_PREFIX . $exception);
            $this->deadLetter($delivery, $run, self::PERMANENT_PREFIX . $exception, $run->retryCount, 0);

            return;
        }

        $timeout = isset($run->job['executionTimeoutSeconds']) && is_numeric($run->job['executionTimeoutSeconds'])
            ? (float) $run->job['executionTimeoutSeconds']
            : $registered->executionTimeout;

        $outcome = $this->runHandler($registered, $run, $abort, $timeout, $start);
        [$result, $error, $reason, $message] = $outcome;
        $suspended = $outcome[4] ?? null;
        $end = microtime(true);

        if ($reason !== null) {
            $this->finishAborted($delivery, $run, $reason, $message, $start, $end, $timeout);
        } elseif ($suspended !== null) {
            $this->finishSuspended($delivery, $run, $suspended, $start, $end);
        } elseif ($error !== null) {
            $this->finishFailed($delivery, $consumer, $registered, $run, $error, $start, $end);
        } else {
            $run->flushLogs();
            $run->status(JobStatus::Completed, start: $start, end: $end, result: $result);
            $this->settle(fn () => ($delivery->ack)());
        }
    }

    /**
     * The fifth element, when set, is the report of a run that durable code suspended.
     *
     * @return array{0: ?string, 1: ?\Throwable, 2: ?AbortReason, 3: string, 4?: array<string, mixed>}
     */
    private function runHandler(ResolvedJob $registered, JobRun $run, Abort $abort, float $timeout, float $start): array
    {
        $interval = $this->options->jobHeartbeatInterval;

        $this->current = [
            'run' => $run,
            'abort' => $abort,
            'deadline' => $timeout > 0 ? $start + $timeout : null,
            'nextBeat' => $interval > 0 ? $start + $interval : null,
        ];

        try {
            $outcome = $this->isolate ? $this->runIsolated($registered, $run, $abort) : $this->runInProcess($registered, $run, $abort);
        } finally {
            $this->current = null;
        }

        // A job that stopped on its own after being aborted (it checked isAborted) is reported as aborted.
        if ($outcome[2] === null && $abort->reason !== null) {
            $outcome = [null, null, $abort->reason, $abort->message];
        }

        // A job that cannot be interrupted is still reported as timed out when it finishes late.
        if ($outcome[2] === null && !isset($outcome[4]) && $timeout > 0 && microtime(true) - $start > $timeout) {
            $abort->trigger(AbortReason::TimedOut, 'Job execution exceeded timeout limit of ' . self::seconds($timeout) . ' seconds');
            $outcome = [null, null, AbortReason::TimedOut, $abort->message];
        }

        return $outcome;
    }

    /**
     * Runs the handler in this process. It cannot be interrupted; cancellation and timeouts take
     * effect when it calls into its context.
     *
     * @return array{0: ?string, 1: ?\Throwable, 2: ?AbortReason, 3: string}
     */
    private function runInProcess(ResolvedJob $registered, JobRun $run, Abort $abort): array
    {
        $durable = null;

        // A short durable sleep waits here, and keeps the housekeeping going.
        $wait = function (float $seconds) use ($abort): void {
            $until = microtime(true) + $seconds;

            while (($left = $until - microtime(true)) > 0) {
                usleep((int) (min($left, 0.1) * 1_000_000));
                $this->tick();

                if ($abort->reason !== null) {
                    throw new JobAbortedException($abort->reason, $abort->message);
                }
            }
        };

        try {
            $durable = new DurableRuntime(DurableRuntime::state($run->job),
                fn (array $checkpoint) => $this->publishCheckpoint($run, $checkpoint), null, $wait);

            $context = new JobContext(
                $run->occurrenceId,
                $run->job,
                $run->retryCount,
                $this->options->instanceId,
                $abort,
                fn (array $log) => $this->logs->add($run->occurrenceId, $this->options->instanceId, $log),
                fn () => $this->tick(),
                $durable,
            );

            $value = ($registered->handler)($context);

            // A job that caught the suspension and returned is still suspended: its wait is not over.
            if ($durable->suspension() !== null) {
                return [null, null, null, '', $durable->report()];
            }

            return [self::serializeResult($value, $run->jobName()), null, null, ''];
        } catch (JobAbortedException $e) {
            return [null, null, $e->reason, $e->getMessage()];
        } catch (JobSuspendedException $e) {
            if ($abort->reason === null && $durable?->suspension() !== null) {
                return [null, null, null, '', $durable->report()];
            }

            return $abort->reason !== null ? [null, null, $abort->reason, $abort->message] : [null, $e, null, ''];
        } catch (\Throwable $e) {
            return $abort->reason !== null ? [null, null, $abort->reason, $abort->message] : [null, $e, null, ''];
        }
    }

    /**
     * Runs the handler in a forked child process, so this process stays free to send heartbeats,
     * watch for cancellation and enforce the timeout, and can stop the job by killing the child.
     * The child sends its logs and its outcome back over a socket pair.
     *
     * @return array{0: ?string, 1: ?\Throwable, 2: ?AbortReason, 3: string}
     */
    private function runIsolated(ResolvedJob $registered, JobRun $run, Abort $abort): array
    {
        $pair = stream_socket_pair(STREAM_PF_UNIX, STREAM_SOCK_STREAM, STREAM_IPPROTO_IP);

        if ($pair === false) {
            return [null, new \RuntimeException('Could not create a socket pair for the job process.'), null, ''];
        }

        $pid = pcntl_fork();

        if ($pid === -1) {
            return [null, new \RuntimeException('Could not fork a process for the job.'), null, ''];
        }

        if ($pid === 0) {
            fclose($pair[0]);
            $this->runChild($registered, $run, $pair[1]);
        }

        fclose($pair[1]);
        stream_set_blocking($pair[0], false);

        $buffer = '';
        $outcome = null;
        $exited = false;

        while (true) {
            $chunk = fread($pair[0], 65536);

            if (is_string($chunk) && $chunk !== '') {
                $buffer .= $chunk;

                while (($newline = strpos($buffer, "\n")) !== false) {
                    $message = json_decode(substr($buffer, 0, $newline), true);
                    $buffer = substr($buffer, $newline + 1);

                    if (isset($message['log'])) {
                        $this->logs->add($run->occurrenceId, $this->options->instanceId, $message['log']);
                    } elseif (isset($message['checkpoint']) && is_array($message['checkpoint'])) {
                        $this->publishCheckpoint($run, $message['checkpoint']);
                    } elseif (is_array($message)) {
                        $outcome = $message;
                    }
                }
            }

            if ($outcome !== null) {
                break;
            }

            if ($exited) {
                break;
            }

            if (pcntl_waitpid($pid, $status, WNOHANG) !== 0) {
                // Read what the child wrote before it went away, then stop.
                $exited = true;

                continue;
            }

            $this->tick();

            if ($abort->reason !== null) {
                posix_kill($pid, SIGKILL);
                pcntl_waitpid($pid, $status);
                fclose($pair[0]);

                return [null, null, $abort->reason, $abort->message];
            }

            usleep(20_000);
        }

        if (!$exited) {
            pcntl_waitpid($pid, $status);
        }

        fclose($pair[0]);

        if ($outcome === null) {
            $how = pcntl_wifsignaled($status) ? 'was killed by signal ' . pcntl_wtermsig($status) : 'exited with code ' . pcntl_wexitstatus($status);

            return [null, new \RuntimeException("The job process {$how} before reporting a result."), null, ''];
        }

        return match (true) {
            isset($outcome['abort']) => [null, null, AbortReason::from($outcome['abort']), (string) ($outcome['message'] ?? '')],
            isset($outcome['error']) => [null, RemoteJobException::fromArray($outcome['error']), null, ''],
            isset($outcome['suspend']) && is_array($outcome['suspend']) => [null, null, null, '', $outcome['suspend']],
            default => [(string) $outcome['result'], null, null, ''],
        };
    }

    /**
     * The job process: runs the handler, reports logs and the outcome, and ends without running
     * the parent's destructors, which would close connections the parent still uses.
     *
     * @param resource $socket
     */
    private function runChild(ResolvedJob $registered, JobRun $run, $socket): never
    {
        // The worker decides when a job stops; Ctrl+C reaching the whole process group must not kill it.
        pcntl_signal(SIGINT, SIG_IGN);
        pcntl_signal(SIGTERM, SIG_DFL);

        $write = static function (array $message) use ($socket): void {
            $line = Protocol::json($message) . "\n";

            for ($written = 0; $written < strlen($line);) {
                $result = fwrite($socket, substr($line, $written));

                if ($result === false || $result === 0) {
                    return;
                }

                $written += $result;
            }
        };

        if ($this->noDestructorsInChild) {
            // A handler that calls exit() must not run destructors either: librdkafka handles
            // inherited from the worker process cannot be destroyed after fork(). Shutdown
            // functions run before destructors.
            register_shutdown_function(static function () use ($write, $socket): void {
                $write(['error' => RemoteJobException::toArray(new \RuntimeException('The job process called exit() before reporting a result.'))]);
                fflush($socket);
                posix_kill(posix_getpid(), SIGKILL);
            });
        }

        $durable = null;

        try {
            // The parent reports finished checkpoints as they come.
            $durable = new DurableRuntime(DurableRuntime::state($run->job), static fn (array $checkpoint) => $write(['checkpoint' => $checkpoint]));

            $context = new JobContext(
                $run->occurrenceId,
                $run->job,
                $run->retryCount,
                $this->options->instanceId,
                new Abort(),
                static fn (array $log) => $write(['log' => $log]),
                static fn () => null,
                $durable,
            );

            $value = ($registered->handler)($context);

            $write($durable->suspension() !== null ? ['suspend' => $durable->report()] : ['result' => self::serializeResult($value, $run->jobName())]);
        } catch (JobAbortedException $e) {
            $write(['abort' => $e->reason->value, 'message' => $e->getMessage()]);
        } catch (JobSuspendedException $e) {
            $write($durable?->suspension() !== null ? ['suspend' => $durable->report()] : ['error' => RemoteJobException::toArray($e)]);
        } catch (\Throwable $e) {
            $write(['error' => RemoteJobException::toArray($e)]);
        }

        fflush($socket);
        posix_kill(posix_getpid(), SIGKILL);

        exit(0); // not reached
    }

    /** Housekeeping while a job runs: cancellation, timeout, shutdown, job heartbeats and log flushing. */
    public function tick(): void
    {
        $current = $this->current;

        if ($current === null || $this->inTick) {
            return;
        }

        $this->inTick = true;

        try {
            $this->runTick($current);
        } finally {
            $this->inTick = false;
        }
    }

    public function hasRunningJob(): bool
    {
        return $this->current !== null;
    }

    /** @param array{run: JobRun, abort: Abort, deadline: ?float, nextBeat: ?float} $current */
    private function runTick(array $current): void
    {
        $now = microtime(true);
        $abort = $current['abort'];

        if ($this->lastTick === null || $now - $this->lastTick >= 0.5) {
            $this->lastTick = $now;

            if ($this->housekeeping !== null) {
                try {
                    ($this->housekeeping)();
                } catch (\Throwable $e) {
                    $this->logger->debug('Housekeeping failed: ' . $e->getMessage());
                }
            }

            if ($current['deadline'] !== null && $now >= $current['deadline']) {
                $abort->trigger(AbortReason::TimedOut, 'Job execution exceeded its timeout');
            }

            if ($this->stopRequestedAt !== null && $now - $this->stopRequestedAt >= $this->options->shutdownTimeout) {
                $abort->trigger(AbortReason::Shutdown, 'Worker is shutting down.');
            }

            if ($current['nextBeat'] !== null && $now >= $current['nextBeat'] && $abort->reason === null) {
                $this->current['nextBeat'] = $now + $this->options->jobHeartbeatInterval;
                $current['run']->status(JobStatus::Running, retry: false);
            }

            if ($this->logs->pending() > 0 && ($this->lastFlush === null || $now - $this->lastFlush >= 0.5)) {
                $this->lastFlush = $now;
                $current['run']->flushLogs();
            }
        }
    }

    private function finishAborted(Delivery $delivery, JobRun $run, AbortReason $reason, string $message, float $start, float $end, float $timeout): void
    {
        if ($reason === AbortReason::Shutdown) {
            // Nobody cancelled this job; it goes back to the queue and runs again.
            $this->logger->warning("Job {$run->jobId()} (occurrence {$run->occurrenceId}) was interrupted by worker shutdown. Returning it to the queue.");
            $run->flushLogs();
            $this->settle(fn () => ($delivery->nack)(true));

            return;
        }

        if ($reason === AbortReason::LeaseLost) {
            // Another instance holds the job now and reports it: no final status and no settlement
            // (the gateway would refuse both).
            $run->log('Warning', 'Job execution was stopped: its lease was taken over by another worker instance', ['Reason' => $message]);
            $run->flushLogs();

            return;
        }

        if ($reason === AbortReason::TimedOut) {
            $seconds = self::seconds($timeout);
            $run->log('Error', "Job execution exceeded timeout limit of {$seconds} seconds", null, 'UserDefined');
            $run->flushLogs();
            $elapsed = (int) round(($end - $start) * 1000);
            $run->status(JobStatus::TimedOut, start: $start, end: $end,
                exception: "Job execution exceeded maximum timeout of {$seconds} seconds ({$elapsed}ms elapsed)");
        } else {
            $run->log('Warning', 'Job execution was cancelled', ['Reason' => $message]);
            $run->flushLogs();
            $run->status(JobStatus::Cancelled, start: $start, end: $end, exception: 'Job cancelled by user or system');
        }

        $this->settle(fn () => ($delivery->ack)());
    }

    /**
     * Durable code waits for a timer or an event: report Suspended with everything the API needs to
     * resume the occurrence, and ack. No retry and no dead letter; the API sends the job again.
     *
     * @param array<string, mixed> $report
     */
    private function finishSuspended(Delivery $delivery, JobRun $run, array $report, float $start, float $end): void
    {
        $until = (string) ($report['suspendUntil'] ?? '');
        $waitSeq = $report['waitSeq'] ?? null;
        $event = null;

        foreach ($waitSeq === null ? [] : ($report['checkpoints'] ?? []) as $checkpoint) {
            if (($checkpoint['seq'] ?? null) === $waitSeq) {
                $event = (string) ($checkpoint['name'] ?? '');
            }
        }

        $run->log('Information', $event !== null
            ? "Suspended: waiting for event '{$event}' until {$until}. The worker is free in the meantime."
            : "Suspended: sleeping until {$until}. The worker is free in the meantime.");
        $run->flushLogs();

        // The API sends this body again, with the merged checkpoints, to resume the occurrence.
        $report['job'] = DurableRuntime::jobBody($delivery->body);

        $run->status(JobStatus::Suspended, start: $start, end: $end, durable: $report);
        $this->settle(fn () => ($delivery->ack)());
    }

    /**
     * Reports a finished durable call at once with a Running status, so a crash afterwards does not repeat it.
     *
     * @param array<string, mixed> $checkpoint
     */
    private function publishCheckpoint(JobRun $run, array $checkpoint): void
    {
        $run->status(JobStatus::Running, durable: ['version' => DurableRuntime::VERSION, 'checkpoints' => [$checkpoint]]);
    }

    private function finishFailed(Delivery $delivery, ?ResolvedJob $consumer, ResolvedJob $registered, JobRun $run, \Throwable $error, float $start, float $end): void
    {
        $exception = Errors::format($error);

        if ($error instanceof RetryAfterException) {
            $retryAt = $error->retryAtIso();
            $run->log('Warning', "⏰ Job asked to be retried at {$retryAt}. Milvaion reruns workflow steps at that time; a standalone job ends here as Failed.",
                ['RetryAfter' => $retryAt], 'Retry');
            $run->flushLogs();
            $run->status(JobStatus::Failed, start: $start, end: $end, exception: "[RETRY AFTER {$retryAt}] {$exception}", retryAfter: $retryAt);
            $this->settle(fn () => ($delivery->ack)());

            return;
        }

        if ($error instanceof PermanentJobException) {
            $run->logError('Permanent job failure (will not retry): ' . $error->getMessage(), $error);
            $run->log('Error', '❌ Permanent failure - job will not be retried. Moving to Dead Letter Queue (DLQ).',
                ['FailureType' => 'Permanent', 'FinalStatus' => 'MovedToDLQ'], 'Retry');
            $run->flushLogs();
            $run->status(JobStatus::Failed, start: $start, end: $end, exception: self::PERMANENT_PREFIX . $exception);
            $this->deadLetter($delivery, $run, self::PERMANENT_PREFIX . $exception, $run->retryCount, 0);

            return;
        }

        $run->logError('Job execution failed: ' . $error->getMessage(), $error);

        $limit = $run->job['maxWorkerRetries'] ?? null;
        $maxRetries = is_numeric($limit) ? min($registered->maxRetries, max(0, (int) $limit)) : $registered->maxRetries;

        if ($run->retryCount < $maxRetries) {
            $delay = self::retryDelay($registered->baseRetryDelay, $run->retryCount);
            $attempt = $run->retryCount + 1;

            $run->log('Warning', "⚠️ Job failed (attempt {$attempt}/{$maxRetries}). Retrying in " . self::seconds($delay) . 's...', [
                'RetryAttempt' => $attempt,
                'MaxRetries' => $maxRetries,
                'DelaySeconds' => $delay,
                'NextRetryTime' => Protocol::time(microtime(true) + $delay),
            ], 'Retry');
            $run->flushLogs();
            $this->retry($delivery, $consumer, $run, $delay, $maxRetries);

            return;
        }

        $final = "Max retries ({$maxRetries}) exceeded. Original exception: {$exception}";

        $run->log('Error', "❌ Job failed after {$maxRetries} retries. Moving to Dead Letter Queue (DLQ).",
            ['TotalRetries' => $maxRetries, 'FinalStatus' => 'MovedToDLQ'], 'Retry');
        $run->flushLogs();
        $run->status(JobStatus::Failed, start: $start, end: microtime(true), exception: $final);
        $this->deadLetter($delivery, $run, $final, $maxRetries, $maxRetries);
    }

    /**
     * Waits out the backoff, republishes the job with a higher retry count and acks the original.
     * The original stays unacked meanwhile, so a crash during the wait gets it redelivered. A broker
     * that schedules retries itself (Kafka) gets the retry right away instead.
     */
    private function retry(Delivery $delivery, ?ResolvedJob $consumer, JobRun $run, float $delay, int $maxRetries): void
    {
        if ($delivery->scheduleRetry !== null || $consumer === null) {
            $this->scheduleRetry($delivery, $run, $delay, $maxRetries);

            return;
        }

        $interval = $this->options->jobHeartbeatInterval;
        $remaining = $delay;

        while ($remaining > 0) {
            $step = $interval > 0 ? min($remaining, $interval) : $remaining;

            if ($this->stopRequestedAt !== null || ($this->sleep)($step)) {
                $this->logger->warning("Worker is stopping during the retry delay of job {$run->jobId()}. Returning it to the queue.");
                $this->settle(fn () => ($delivery->nack)(true));

                return;
            }

            $remaining -= $step;

            if ($remaining > 0 && $interval > 0) {
                $run->status(JobStatus::Running, retry: false);
            }
        }

        try {
            $this->publisher->publish('', $consumer->queue, $delivery->body, true, $run->occurrenceId,
                ['CorrelationId' => $run->occurrenceId, 'x-retry-count' => $run->retryCount + 1, 'MaxRetries' => $maxRetries]);
        } catch (\Throwable $e) {
            $this->logger->error("Failed to republish job {$run->jobId()} for retry. Dead-lettering the message: {$e->getMessage()}");
            $this->reject($delivery, 'the job could not be republished for retry: ' . $e->getMessage());

            return;
        }

        $this->settle(fn () => ($delivery->ack)());
    }

    /**
     * Hands the next attempt to the broker, settles the original and keeps the occurrence's
     * heartbeat going until the attempt is due, since the occurrence stays Running.
     */
    private function scheduleRetry(Delivery $delivery, JobRun $run, float $delay, int $maxRetries): void
    {
        $due = microtime(true) + $delay;

        try {
            if ($delivery->scheduleRetry === null) {
                throw new \RuntimeException('The delivery cannot be retried.');
            }

            ($delivery->scheduleRetry)(new RetryRequest($run->jobId(), $run->occurrenceId, $run->retryCount + 1, $maxRetries, $due));
        } catch (\Throwable $e) {
            $this->logger->error("Failed to schedule job {$run->jobId()} for retry. Dead-lettering the message: {$e->getMessage()}");
            $this->reject($delivery, 'the job could not be scheduled for retry: ' . $e->getMessage());

            return;
        }

        $this->settle(fn () => ($delivery->ack)());
        $this->heartbeatUntil($run, $due);
    }

    /**
     * Sends Running statuses every jobHeartbeatInterval for an occurrence that waits for its next
     * attempt, until $due. Driven by heartbeatWaiting(), which the worker calls regularly.
     */
    public function heartbeatUntil(JobRun $run, float $due): void
    {
        $interval = $this->options->jobHeartbeatInterval;

        if ($interval > 0 && $due > microtime(true)) {
            $this->waiting[$run->occurrenceId] = ['run' => $run, 'due' => $due, 'next' => microtime(true) + $interval];
        }
    }

    public function stopHeartbeat(string $occurrenceId): void
    {
        unset($this->waiting[$occurrenceId]);
    }

    /** Sends the heartbeats of waiting occurrences that are due. */
    public function heartbeatWaiting(): void
    {
        $now = microtime(true);

        foreach ($this->waiting as $occurrenceId => $entry) {
            if ($now >= $entry['due'] || $this->stopRequestedAt !== null) {
                unset($this->waiting[$occurrenceId]);
            } elseif ($now >= $entry['next']) {
                $this->waiting[$occurrenceId]['next'] = $now + $this->options->jobHeartbeatInterval;
                $entry['run']->status(JobStatus::Running, retry: false);
            }
        }
    }

    /** Dead-letters a message that cannot be processed, saying why when the broker can carry it. */
    private function reject(Delivery $delivery, string $reason): void
    {
        $this->settle(fn () => $delivery->reject !== null ? ($delivery->reject)($reason) : ($delivery->nack)(false));
    }

    public static function retryDelay(float $baseRetryDelay, int $retryCount): float
    {
        return $baseRetryDelay * (2 ** $retryCount);
    }

    private function deadLetter(Delivery $delivery, JobRun $run, string $exception, int $retryCount, int $maxRetries): void
    {
        $body = Protocol::json([
            'id' => $run->jobId(),
            'displayName' => $run->job['displayName'] ?? null,
            'jobNameInWorker' => $run->jobName(),
            'jobData' => $run->job['jobData'] ?? null,
            'executeAt' => $run->job['executeAt'] ?? null,
            'status' => JobStatus::Failed->value,
            'exception' => $exception,
        ]);

        try {
            $this->publisher->publish(Protocol::EXCHANGE_DEAD_LETTER, Protocol::DEAD_LETTER_ROUTING_KEY, $body, true, $run->occurrenceId,
                ['CorrelationId' => $run->occurrenceId, 'x-retry-count' => $retryCount, 'MaxRetries' => $maxRetries]);
        } catch (\Throwable $e) {
            // The queue dead-letters a rejected message itself, just without the exception details.
            $this->logger->error("Failed to publish job {$run->jobId()} to the dead letter queue. Rejecting the message instead: {$e->getMessage()}");
            $this->reject($delivery, 'the dead letter could not be published: ' . $e->getMessage());

            return;
        }

        $this->settle(fn () => ($delivery->ack)());
    }

    private function settle(\Closure $action): void
    {
        try {
            $action();
        } catch (\Throwable $e) {
            // An ack or nack on a channel that has closed: the broker redelivers the message.
            $this->logger->warning('Could not settle a message; the broker will redeliver it: ' . $e->getMessage());
        }
    }

    /** @return array<string, mixed>|null */
    public static function parseJob(string $body): ?array
    {
        try {
            $job = json_decode($body, true, 512, JSON_THROW_ON_ERROR);
        } catch (\JsonException) {
            return null;
        }

        if (!is_array($job) || !is_string($job['id'] ?? null) || !is_string($job['jobNameInWorker'] ?? null)) {
            return null;
        }

        return $job;
    }

    /**
     * Occurrence id from the OccurrenceId header, the CorrelationId header or the correlation id property.
     *
     * @param array<string, mixed> $headers
     */
    public static function parseOccurrenceId(array $headers, ?string $correlationId): ?string
    {
        foreach ([$headers['OccurrenceId'] ?? null, $headers['CorrelationId'] ?? null, $correlationId] as $candidate) {
            if (is_string($candidate) && preg_match(self::GUID, trim($candidate))) {
                return trim($candidate);
            }
        }

        return null;
    }

    /** @param array<string, mixed> $headers */
    public static function parseRetryCount(array $headers): int
    {
        $value = $headers['x-retry-count'] ?? null;

        if (is_int($value)) {
            return max(0, $value);
        }

        if (is_string($value) && ctype_digit(trim($value))) {
            return (int) $value;
        }

        // The .NET SDK reads a 4-byte value as a little-endian int.
        if (is_string($value) && strlen($value) === 4) {
            return max(0, unpack('l', $value)[1]);
        }

        return 0;
    }

    public static function serializeResult(mixed $value, string $jobName): string
    {
        return match (true) {
            $value === null => "Job {$jobName} completed successfully",
            is_string($value) => $value,
            default => Protocol::json($value),
        };
    }

    public static function seconds(float $value): string
    {
        return $value == floor($value) ? (string) (int) $value : rtrim(rtrim(sprintf('%.3F', $value), '0'), '.');
    }
}
