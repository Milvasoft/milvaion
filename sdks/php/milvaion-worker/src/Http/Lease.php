<?php

declare(strict_types=1);

namespace Milvasoft\Milvaion\Worker\Http;

/** A job leased from the worker gateway. @internal */
final class Lease
{
    /** The gateway has been told the outcome (or was tried); nothing renews the lease any more. */
    public bool $settled = false;
    /** The gateway said the lease is not held any more; the job is delivered again. */
    public bool $lost = false;

    public function __construct(
        public readonly int $id,
        public readonly string $leaseId,
        public readonly string $occurrenceId,
        public readonly int $retryCount,
        public readonly bool $redelivered,
        public readonly string $body,
    ) {
    }

    /** @param array<mixed> $job One entry of the jobs of a lease answer. */
    public static function fromJob(array $job): self
    {
        $id = GatewayClient::property($job, 'id');
        $retryCount = GatewayClient::property($job, 'retryCount');
        $body = GatewayClient::property($job, 'body');

        return new self(
            is_numeric($id) ? (int) $id : 0,
            (string) (GatewayClient::property($job, 'leaseId') ?? ''),
            (string) (GatewayClient::property($job, 'occurrenceId') ?? ''),
            is_numeric($retryCount) ? max(0, (int) $retryCount) : 0,
            (bool) GatewayClient::property($job, 'redelivered'),
            is_string($body) ? $body : '',
        );
    }

    /** @return array{id: int, leaseId: string} */
    public function key(): array
    {
        return ['id' => $this->id, 'leaseId' => $this->leaseId];
    }
}
