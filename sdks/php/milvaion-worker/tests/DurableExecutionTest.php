<?php

declare(strict_types=1);

namespace Milvasoft\Milvaion\Worker\Tests;

use Milvasoft\Milvaion\Worker\Abort;
use Milvasoft\Milvaion\Worker\CancellationRegistry;
use Milvasoft\Milvaion\Worker\Delivery;
use Milvasoft\Milvaion\Worker\DurableEvent;
use Milvasoft\Milvaion\Worker\DurableRuntime;
use Milvasoft\Milvaion\Worker\JobContext;
use Milvasoft\Milvaion\Worker\JobOptions;
use Milvasoft\Milvaion\Worker\JobStatus;
use Milvasoft\Milvaion\Worker\JobSuspendedException;
use Milvasoft\Milvaion\Worker\LogBuffer;
use Milvasoft\Milvaion\Worker\PermanentJobException;
use Milvasoft\Milvaion\Worker\Processor;
use Milvasoft\Milvaion\Worker\Protocol;
use Milvasoft\Milvaion\Worker\Publisher;
use Milvasoft\Milvaion\Worker\WorkerOptions;
use PHPUnit\Framework\TestCase;
use Psr\Log\NullLogger;

final class DurablePublisher implements Publisher
{
    /** @var list<array{exchange: string, key: string, body: mixed, headers: ?array<string, mixed>}> */
    public array $messages = [];

    public function publish(string $exchange, string $routingKey, string $body, bool $persistent = true, ?string $correlationId = null, ?array $headers = null): void
    {
        $this->messages[] = ['exchange' => $exchange, 'key' => $routingKey, 'body' => json_decode($body, true), 'headers' => $headers];
    }

    /** @return list<array<string, mixed>> */
    public function statuses(): array
    {
        return array_values(array_map(fn ($m) => $m['body'], array_filter($this->messages, fn ($m) => $m['exchange'] === '' && $m['key'] === Protocol::QUEUE_STATUS_UPDATES)));
    }

    /** @return list<array<string, mixed>> */
    public function deadLettered(): array
    {
        return array_values(array_filter($this->messages, fn ($m) => $m['exchange'] === Protocol::EXCHANGE_DEAD_LETTER));
    }

    /** @return list<array<string, mixed>> messages republished for a retry */
    public function retries(): array
    {
        return array_values(array_filter($this->messages, fn ($m) => $m['exchange'] === '' && !in_array($m['key'], [Protocol::QUEUE_STATUS_UPDATES, Protocol::QUEUE_WORKER_LOGS], true)));
    }
}

/** The job of the .NET tests: a charge step, an hour's sleep, a wait for approval and a ship step. */
final class OrderJob
{
    public int $chargeRuns = 0;
    public int $shipRuns = 0;
    public mixed $charged = null;
    public ?DurableEvent $approval = null;

    public function __invoke(JobContext $ctx): void
    {
        $this->charged = $ctx->step('charge', function () {
            $this->chargeRuns++;

            return 42;
        });

        $ctx->sleep(3600);

        $this->approval = $ctx->waitForEvent('order.approved', 86400, 'order-1');

        $ctx->step('ship', function () {
            $this->shipRuns++;

            return null;
        });
    }
}

final class DurableExecutionTest extends TestCase
{
    private const OCCURRENCE_ID = '0193a6c2-5d1e-7c41-9a3b-2f6e8d4c1b00';
    private const JOB_ID = '0193a6c2-0000-7c41-9a3b-2f6e8d4c1b99';

    private DurablePublisher $pub;
    private Processor $processor;
    /** @var list<string> */
    private array $settled = [];
    /** @var array<int, array<string, mixed>> the checkpoints the "API" kept, by position */
    private array $history = [];
    /** @var array<string, mixed>|null the Suspended status of the last run */
    private ?array $suspended = null;

    private function setUpProcessor(callable $handler, ?JobOptions $jobOptions = null): void
    {
        $options = new WorkerOptions(workerId: 'php-worker', redisUrl: null, jobHeartbeatInterval: 0, instanceId: 'php-worker-abcd1234');
        $this->pub = new DurablePublisher();
        $logs = new LogBuffer(fn (string $batch) => $this->pub->publish('', Protocol::QUEUE_WORKER_LOGS, $batch), new NullLogger());
        $jobs = ['orderjob' => ($jobOptions ?? new JobOptions())->resolve('OrderJob', \Closure::fromCallable($handler), $options)];

        $this->processor = new Processor($options, $jobs, $this->pub, $logs, new CancellationRegistry(), new NullLogger());
        $this->processor->sleep = fn (float $seconds): bool => false;
        $this->history = [];
        $this->suspended = null;
    }

    /** @param array<string, mixed>|null $durable */
    private function body(?array $durable = null): string
    {
        $job = ['id' => self::JOB_ID, 'displayName' => 'Order', 'jobNameInWorker' => 'OrderJob', 'jobData' => '{}', 'tags' => new \stdClass()];

        if ($durable !== null) {
            $job['durable'] = $durable;
        }

        return Protocol::json($job);
    }

    /**
     * Runs one delivery and keeps what it reported, merged the way the API merges checkpoints.
     *
     * @return list<array<string, mixed>> the status updates of this run
     */
    private function deliver(string $body): array
    {
        $this->settled = [];
        $before = count($this->pub->statuses());

        $this->processor->handle(new Delivery(
            $body,
            ['OccurrenceId' => self::OCCURRENCE_ID],
            null,
            false,
            function (): void {
                $this->settled[] = 'ack';
            },
            function (bool $requeue): void {
                $this->settled[] = $requeue ? 'requeue' : 'nack';
            },
        ));

        $statuses = array_slice($this->pub->statuses(), $before);
        $this->suspended = null;

        foreach ($statuses as $status) {
            foreach ($status['durable']['checkpoints'] ?? [] as $checkpoint) {
                $kept = $this->history[$checkpoint['seq']] ?? null;

                if ($kept === null || (!$kept['done'] && $checkpoint['done'])) {
                    $this->history[$checkpoint['seq']] = $checkpoint;
                }
            }

            if ($status['status'] === JobStatus::Suspended->value) {
                $this->suspended = $status;
            }
        }

        return $statuses;
    }

    /**
     * The body the API sends to resume the last suspended run. $event: the payload of the event
     * that arrived; false: the wait timed out; null: no event (a sleep).
     */
    private function resumeBody(int $resume, string|false|null $event = null): string
    {
        $this->assertNotNull($this->suspended, 'the last run suspended');
        $waitSeq = $this->suspended['durable']['waitSeq'] ?? null;

        if ($waitSeq !== null && $event !== null) {
            $this->history[$waitSeq]['done'] = true;

            if ($event === false) {
                $this->history[$waitSeq]['timedOut'] = true;
            } else {
                $this->history[$waitSeq]['result'] = $event;
            }
        }

        // The API resumes a sleep when its time is reached; here no time passed, so the timer is moved back.
        foreach ($this->history as $seq => $checkpoint) {
            if ($checkpoint['kind'] === DurableRuntime::KIND_SLEEP && !$checkpoint['done']) {
                $this->history[$seq]['until'] = Protocol::time(microtime(true) - 1);
            }
        }

        $job = $this->suspended['durable']['job'];
        $job['durable'] = ['version' => 1, 'resume' => $resume, 'checkpoints' => array_values($this->history)];

        return Protocol::json($job);
    }

    /** @param list<array<string, mixed>> $statuses @return list<int> */
    private static function codes(array $statuses): array
    {
        return array_map(fn ($s) => $s['status'], $statuses);
    }

    public function testFirstRunRunsTheStepOnceAndSuspendsAtALongSleep(): void
    {
        $job = new OrderJob();
        $this->setUpProcessor($job);

        $statuses = $this->deliver($this->body());

        $this->assertSame(1, $job->chargeRuns);
        $this->assertSame(['ack'], $this->settled);
        $this->assertSame([], $this->pub->deadLettered());
        $this->assertSame([], $this->pub->retries());
        $this->assertSame([JobStatus::Running->value, JobStatus::Running->value, JobStatus::Suspended->value], self::codes($statuses));

        $durable = end($statuses)['durable'];
        $until = (new \DateTimeImmutable($durable['suspendUntil']))->getTimestamp();
        $this->assertEqualsWithDelta(time() + 3600, $until, 60);
        $this->assertArrayNotHasKey('waitSeq', $durable);
        $this->assertSame(1, $durable['version']);
        $this->assertCount(2, $durable['checkpoints']);
        $this->assertSame([0, 0, 'charge', '42', true], [$durable['checkpoints'][0]['seq'], $durable['checkpoints'][0]['kind'], $durable['checkpoints'][0]['name'], $durable['checkpoints'][0]['result'], $durable['checkpoints'][0]['done']]);
        $this->assertSame([1, 1, 'sleep', false], [$durable['checkpoints'][1]['seq'], $durable['checkpoints'][1]['kind'], $durable['checkpoints'][1]['name'], $durable['checkpoints'][1]['done']]);
        $this->assertArrayHasKey('until', $durable['checkpoints'][1]);
    }

    public function testAFinishedStepIsReportedAtOnceWithARunningStatus(): void
    {
        $job = new OrderJob();
        $this->setUpProcessor($job);

        $statuses = $this->deliver($this->body());

        $this->assertSame(JobStatus::Running->value, $statuses[1]['status']);
        $this->assertSame(1, $statuses[1]['durable']['version']);
        $this->assertCount(1, $statuses[1]['durable']['checkpoints']);
        $this->assertSame(['charge', '42', true], [$statuses[1]['durable']['checkpoints'][0]['name'], $statuses[1]['durable']['checkpoints'][0]['result'], $statuses[1]['durable']['checkpoints'][0]['done']]);
    }

    public function testRuntimeReportsAFinishedStepRightAway(): void
    {
        $published = [];
        $runtime = new DurableRuntime(null, function (array $checkpoint) use (&$published): void {
            $published[] = $checkpoint;
        });

        $this->assertSame('x', $runtime->step('a', fn () => 'x'));

        $this->assertCount(1, $published);
        $this->assertSame(['a', '"x"', true, false], [$published[0]['name'], $published[0]['result'], $published[0]['done'], $published[0]['timedOut']]);
    }

    public function testResumeReplaysFinishedStepsAndSuspendsAtTheEventWait(): void
    {
        $job = new OrderJob();
        $this->setUpProcessor($job);
        $this->deliver($this->body());

        $statuses = $this->deliver($this->resumeBody(1));

        $this->assertSame(1, $job->chargeRuns, 'the step result is replayed, not run again');
        $this->assertSame(42, $job->charged);
        $this->assertSame(['ack'], $this->settled);
        $this->assertSame(JobStatus::Suspended->value, end($statuses)['status']);

        $durable = end($statuses)['durable'];
        $this->assertSame(2, $durable['waitSeq']);
        $events = array_values(array_filter($durable['checkpoints'], fn ($c) => $c['kind'] === DurableRuntime::KIND_EVENT));
        $this->assertCount(1, $events);
        $this->assertSame(['order.approved', 'order-1', false], [$events[0]['name'], $events[0]['correlation'], $events[0]['done']]);

        // The sleep that was due is reported as done.
        $this->assertTrue($this->history[1]['done']);
    }

    public function testAnEventResumesWithItsPayloadAndTheJobFinishes(): void
    {
        $job = new OrderJob();
        $this->setUpProcessor($job);
        $this->deliver($this->body());
        $this->deliver($this->resumeBody(1));

        $statuses = $this->deliver($this->resumeBody(2, '{"approvedBy":"ayse"}'));

        $this->assertSame(JobStatus::Completed->value, end($statuses)['status']);
        $this->assertTrue($job->approval->received);
        $this->assertSame('ayse', $job->approval->data()['approvedBy']);
        $this->assertSame(1, $job->chargeRuns);
        $this->assertSame(1, $job->shipRuns);
    }

    public function testATimedOutWaitResumesWithoutTheEvent(): void
    {
        $job = new OrderJob();
        $this->setUpProcessor($job);
        $this->deliver($this->body());
        $this->deliver($this->resumeBody(1));

        $statuses = $this->deliver($this->resumeBody(2, false));

        $this->assertSame(JobStatus::Completed->value, end($statuses)['status']);
        $this->assertFalse($job->approval->received);
        $this->assertNull($job->approval->payload);
        $this->assertNull($job->approval->data());
    }

    public function testADeadlineTheApiHasNotClosedTimesOutInTheWorker(): void
    {
        $job = new OrderJob();
        $this->setUpProcessor($job);

        $statuses = $this->deliver($this->body(['version' => 1, 'resume' => 2, 'checkpoints' => [
            ['seq' => 0, 'kind' => 0, 'name' => 'charge', 'result' => '42', 'done' => true],
            ['seq' => 1, 'kind' => 1, 'name' => 'sleep', 'until' => Protocol::time(microtime(true) - 7200), 'done' => true],
            ['seq' => 2, 'kind' => 2, 'name' => 'order.approved', 'correlation' => 'order-1', 'until' => Protocol::time(microtime(true) - 1), 'done' => false],
        ]]));

        $this->assertSame(JobStatus::Completed->value, end($statuses)['status']);
        $this->assertFalse($job->approval->received);
        $this->assertSame(0, $job->chargeRuns);
        $this->assertTrue($this->history[2]['done']);
        $this->assertTrue($this->history[2]['timedOut']);
    }

    public function testACrashAfterAStepDoesNotRunTheStepAgain(): void
    {
        // The worker died after it reported the charge step; the occurrence is sent again with that checkpoint.
        $job = new OrderJob();
        $this->setUpProcessor($job);

        $statuses = $this->deliver($this->body(['version' => 1, 'resume' => 1, 'checkpoints' => [
            ['seq' => 0, 'kind' => 0, 'name' => 'charge', 'result' => '7', 'done' => true],
        ]]));

        $this->assertSame(0, $job->chargeRuns);
        $this->assertSame(7, $job->charged);
        $this->assertSame(JobStatus::Suspended->value, end($statuses)['status']);
    }

    public function testChangedCodeFailsPermanentlyWithAClearError(): void
    {
        $job = new OrderJob();
        $this->setUpProcessor($job);

        $statuses = $this->deliver($this->body(['Version' => 1, 'Resume' => 1, 'Checkpoints' => [
            ['Seq' => 0, 'Kind' => 0, 'Name' => 'reserve', 'Result' => '1', 'Done' => true],
        ]]));

        $final = end($statuses);
        $this->assertSame(JobStatus::Failed->value, $final['status']);
        $this->assertStringStartsWith('[PERMANENT FAILURE] ', $final['exception']);
        $this->assertStringContainsString('does not match at position 0', $final['exception']);
        $this->assertStringContainsString("step 'charge'", $final['exception']);
        $this->assertStringContainsString("step 'reserve'", $final['exception']);
        $this->assertSame(0, $job->chargeRuns);
        $this->assertSame(0, $this->pub->deadLettered()[0]['headers']['MaxRetries']);
    }

    public function testANewerProtocolFailsPermanently(): void
    {
        $job = new OrderJob();
        $this->setUpProcessor($job);

        $statuses = $this->deliver($this->body(['version' => DurableRuntime::VERSION + 1, 'resume' => 1, 'checkpoints' => []]));

        $final = end($statuses);
        $this->assertSame(JobStatus::Failed->value, $final['status']);
        $this->assertStringStartsWith('[PERMANENT FAILURE] ', $final['exception']);
        $this->assertStringContainsString('Upgrade the worker SDK', $final['exception']);
        $this->assertSame(0, $job->chargeRuns);
        $this->assertCount(1, $this->pub->deadLettered());
    }

    public function testASwallowedSuspensionStillSuspends(): void
    {
        $after = null;
        $this->setUpProcessor(function (JobContext $ctx) use (&$after) {
            try {
                $ctx->sleep(300);
            } catch (\Exception) {
                // Wrong, but common.
            }

            try {
                $ctx->step('after', fn () => 1);
            } catch (JobSuspendedException $e) {
                $after = $e;
            }

            return 'done';
        });

        $statuses = $this->deliver($this->body());

        $this->assertSame(JobStatus::Suspended->value, end($statuses)['status']);
        $this->assertNotEmpty(end($statuses)['durable']['suspendUntil']);
        $this->assertInstanceOf(JobSuspendedException::class, $after, 'a durable call after the suspension suspends again');
        $this->assertSame(['ack'], $this->settled);
    }

    public function testAShortSleepWaitsInTheWorker(): void
    {
        $this->setUpProcessor(fn (JobContext $ctx) => $ctx->sleep(0.02));

        $statuses = $this->deliver($this->body());

        $this->assertSame([JobStatus::Running->value, JobStatus::Running->value, JobStatus::Completed->value], self::codes($statuses));
        $this->assertSame(['sleep', 1, true], [$statuses[1]['durable']['checkpoints'][0]['name'], $statuses[1]['durable']['checkpoints'][0]['kind'], $statuses[1]['durable']['checkpoints'][0]['done']]);
    }

    public function testADurableCallInsideAStepIsRefused(): void
    {
        $this->setUpProcessor(fn (JobContext $ctx) => $ctx->step('a', fn () => $ctx->step('b', fn () => 2)), new JobOptions(maxRetries: 0));

        $statuses = $this->deliver($this->body());

        $final = end($statuses);
        $this->assertSame(JobStatus::Failed->value, $final['status']);
        $this->assertStringContainsString('must not run in parallel or inside a step', $final['exception']);
    }

    public function testTheStepCanBeUsedAgainAfterARefusedNestedCall(): void
    {
        $runtime = new DurableRuntime(null);

        $inner = null;
        $runtime->step('a', function () use ($runtime, &$inner) {
            try {
                $runtime->step('b', fn () => 2);
            } catch (\LogicException $e) {
                $inner = $e;
            }

            return 1;
        });

        $this->assertInstanceOf(\LogicException::class, $inner);
        $this->assertSame(3, $runtime->step('c', fn () => 3));
    }

    public function testTheJobBodySentBackLeavesOutTheOldDurableState(): void
    {
        $job = DurableRuntime::jobBody('{"id":"0193b7a4-0000-7000-8000-000000000001","jobNameInWorker":"OrderJob","Durable":{"resume":1,"checkpoints":[]},"jobData":"{}","tags":{}}');

        $this->assertSame('{"id":"0193b7a4-0000-7000-8000-000000000001","jobNameInWorker":"OrderJob","jobData":"{}","tags":{}}', Protocol::json($job));
    }

    public function testTheSuspendedStatusCarriesTheJobBodyWithoutDurable(): void
    {
        $job = new OrderJob();
        $this->setUpProcessor($job);
        $this->deliver($this->body());

        $statuses = $this->deliver($this->resumeBody(1));

        $sent = end($statuses)['durable']['job'];
        $this->assertArrayNotHasKey('durable', $sent);
        $this->assertSame([self::JOB_ID, 'OrderJob', '{}'], [$sent['id'], $sent['jobNameInWorker'], $sent['jobData']]);
        $this->assertArrayHasKey('tags', $sent);
    }

    public function testEveryStatusUpdateCarriesResume(): void
    {
        $job = new OrderJob();
        $this->setUpProcessor($job);

        $first = $this->deliver($this->body());
        $second = $this->deliver($this->resumeBody(1));
        $third = $this->deliver($this->resumeBody(2, '{}'));

        $this->assertSame([0], array_values(array_unique(array_map(fn ($s) => $s['resume'], $first))));
        $this->assertSame([1], array_values(array_unique(array_map(fn ($s) => $s['resume'], $second))));
        $this->assertSame([2], array_values(array_unique(array_map(fn ($s) => $s['resume'], $third))));
    }

    public function testAStepResultOverTheLimitFailsPermanently(): void
    {
        $this->setUpProcessor(fn (JobContext $ctx) => $ctx->step('big', fn () => str_repeat('a', DurableRuntime::MAX_RESULT_LENGTH)));

        $statuses = $this->deliver($this->body());

        $final = end($statuses);
        $this->assertSame(JobStatus::Failed->value, $final['status']);
        $this->assertStringStartsWith('[PERMANENT FAILURE] ', $final['exception']);
        $this->assertStringContainsString('at most 262144', $final['exception']);
    }

    public function testAtMostAThousandDurableCalls(): void
    {
        $this->setUpProcessor(function (JobContext $ctx) {
            for ($i = 0; $i <= DurableRuntime::MAX_CHECKPOINTS; $i++) {
                $ctx->step("s{$i}", fn () => $i);
            }
        });

        $statuses = $this->deliver($this->body());

        $final = end($statuses);
        $this->assertSame(JobStatus::Failed->value, $final['status']);
        $this->assertStringStartsWith('[PERMANENT FAILURE] ', $final['exception']);
        $this->assertStringContainsString('at most 1000 durable calls', $final['exception']);
    }

    public function testADurableCallOutsideAWorkerIsNotSupported(): void
    {
        $ctx = new JobContext(self::OCCURRENCE_ID, ['id' => self::JOB_ID, 'jobNameInWorker' => 'OrderJob'], 0, 'i', new Abort(), fn () => null, fn () => null);

        $this->expectException(\LogicException::class);
        $ctx->sleep(1);
    }

    public function testJobSuspendedExceptionIsNotAPermanentFailure(): void
    {
        $this->assertFalse(is_subclass_of(JobSuspendedException::class, PermanentJobException::class));
    }
}
