<?php

declare(strict_types=1);

namespace Milvasoft\Milvaion\Worker;

/**
 * Thrown by a durable call ($ctx->sleep() past 10 seconds, $ctx->waitForEvent()) to stop the job
 * code while the occurrence waits. Do not catch it: let it leave the handler. The worker reports
 * the occurrence as Suspended and the API sends it again when the wait is over. A handler that
 * catches it anyway is still suspended, and every further durable call throws it again.
 */
final class JobSuspendedException extends \RuntimeException
{
    /** @param float $until When the occurrence is resumed at the latest, as a Unix timestamp. */
    public function __construct(public readonly float $until, string $message)
    {
        parent::__construct($message);
    }
}
