<?php

declare(strict_types=1);

namespace Milvasoft\Milvaion\Worker;

/**
 * A resumed occurrence made a durable call that does not match what an earlier run recorded at the
 * same position: the code between durable calls took another path, or steps were renamed,
 * reordered or removed while the occurrence was suspended. The occurrence fails permanently.
 */
final class NonDeterministicReplayException extends PermanentJobException
{
}
