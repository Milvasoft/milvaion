<?php

declare(strict_types=1);

namespace Milvasoft\Milvaion\Worker\Http;

/**
 * A request to the worker gateway failed. $status is the HTTP status of the answer, or 0 when no
 * answer arrived (connection refused, timeout, invalid answer).
 */
final class GatewayException extends \RuntimeException
{
    public function __construct(string $message, public readonly int $status = 0, ?\Throwable $previous = null)
    {
        parent::__construct($message, $status, $previous);
    }

    /** Whether the same request may succeed when it is sent again. */
    public function isTransient(): bool
    {
        return $this->status === 0 || $this->status >= 500 || $this->status === 408 || $this->status === 429;
    }

    public static function transient(\Throwable $error): bool
    {
        return !$error instanceof self || $error->isTransient();
    }
}
