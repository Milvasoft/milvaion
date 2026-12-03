<?php

declare(strict_types=1);

namespace Milvasoft\Milvaion\Worker\Tests;

use Milvasoft\Milvaion\Worker\RedisKeyChecker;
use Milvasoft\Milvaion\Worker\RegistrationCheck;
use Milvasoft\Milvaion\Worker\WorkerOptions;
use PHPUnit\Framework\TestCase;
use Psr\Log\NullLogger;

/** A RabbitMQ worker registers again when the scheduler has forgotten it. */
final class RegistrationCheckTest extends TestCase
{
    private const WORKER_KEY = 'Milvaion:JobScheduler:workers:php-worker';
    private const INSTANCE_KEY = 'Milvaion:JobScheduler:workers:php-worker:instances:php-worker-abcd1234';

    /** @var array<string, bool> keys that exist in the fake Redis */
    private array $keys = [];
    /** @var list<list<string>> */
    private array $asked = [];
    private int $registrations = 0;
    private bool $redisAvailable = true;

    private function check(float $heartbeatInterval = 30, float $start = 1000.0): RegistrationCheck
    {
        $options = new WorkerOptions(workerId: 'php-worker', heartbeatInterval: $heartbeatInterval, instanceId: 'php-worker-abcd1234');

        return new RegistrationCheck(
            $options,
            function (array $keys): ?bool {
                $this->asked[] = $keys;

                if (!$this->redisAvailable) {
                    return null;
                }

                foreach ($keys as $key) {
                    if (!($this->keys[$key] ?? false)) {
                        return false;
                    }
                }

                return true;
            },
            function (): void {
                $this->registrations++;
            },
            new NullLogger(),
            $start,
        );
    }

    public function testChecksTheWorkerAndTheInstanceKey(): void
    {
        $this->assertSame([self::WORKER_KEY, self::INSTANCE_KEY], $this->check()->keys());
    }

    public function testRegistersAgainWhenTheWorkerKeyIsGone(): void
    {
        // A heartbeat recreated the instance key, but the worker key (job types, limits) is gone.
        $this->keys = [self::INSTANCE_KEY => true];
        $check = $this->check();

        $this->assertTrue($check->afterHeartbeat(1030.0));
        $this->assertSame(1, $this->registrations);
    }

    public function testRegistersAgainWhenTheInstanceKeyIsGone(): void
    {
        $this->keys = [self::WORKER_KEY => true];

        $this->assertTrue($this->check()->afterHeartbeat(1030.0));
        $this->assertSame(1, $this->registrations);
    }

    public function testDoesNothingWhileBothKeysExist(): void
    {
        $this->keys = [self::WORKER_KEY => true, self::INSTANCE_KEY => true];

        $this->assertFalse($this->check()->afterHeartbeat(1030.0));
        $this->assertCount(1, $this->asked);
        $this->assertSame(0, $this->registrations);
    }

    public function testChecksAtMostOncePerIntervalAndNotBeforeTheFirstInterval(): void
    {
        $check = $this->check(heartbeatInterval: 30);

        // The first check waits one interval after start.
        $this->assertFalse($check->afterHeartbeat(1000.0));
        $this->assertFalse($check->afterHeartbeat(1029.0));
        $this->assertSame([], $this->asked);

        $this->assertTrue($check->afterHeartbeat(1030.0));
        $this->assertFalse($check->afterHeartbeat(1045.0));
        $this->assertTrue($check->afterHeartbeat(1060.0));
        $this->assertCount(2, $this->asked);
        $this->assertSame(2, $this->registrations);
    }

    public function testIntervalIsAtLeastTenSeconds(): void
    {
        $check = $this->check(heartbeatInterval: 2);
        $this->assertSame(10.0, $check->interval());

        $this->assertFalse($check->afterHeartbeat(1005.0));
        $this->assertTrue($check->afterHeartbeat(1010.0));
    }

    public function testSkipsSilentlyWithoutRedis(): void
    {
        $this->redisAvailable = false;

        $this->assertFalse($this->check()->afterHeartbeat(1030.0));
        $this->assertSame(0, $this->registrations);
    }

    public function testAFailingCheckOrRegistrationDoesNotThrow(): void
    {
        $options = new WorkerOptions(workerId: 'php-worker', instanceId: 'php-worker-abcd1234');
        $throwing = new RegistrationCheck($options, static fn (array $keys): ?bool => throw new \RuntimeException('redis down'),
            static fn () => null, new NullLogger(), 0.0);
        $this->assertFalse($throwing->afterHeartbeat(100.0));

        $refused = new RegistrationCheck($options, static fn (array $keys): ?bool => false,
            static fn () => throw new \RuntimeException('broker down'), new NullLogger(), 0.0);
        $this->assertFalse($refused->afterHeartbeat(100.0));
    }

    public function testKeyCheckerReportsUnknownWhenRedisCannotBeReached(): void
    {
        $checker = new RedisKeyChecker('redis://127.0.0.1:1', 1, new NullLogger());

        $this->assertNull($checker->allExist([self::WORKER_KEY, self::INSTANCE_KEY]));
        $checker->close();
    }
}
