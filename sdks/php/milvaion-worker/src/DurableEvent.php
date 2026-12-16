<?php

declare(strict_types=1);

namespace Milvasoft\Milvaion\Worker;

/** What JobContext::waitForEvent() returns: the event that arrived, or that none did before the timeout. */
final class DurableEvent
{
    /** @internal */
    public function __construct(
        /** The event name waited for. */
        public readonly string $name,
        /** False when the wait timed out. */
        public readonly bool $received,
        /** The event's payload as JSON text; null when the wait timed out or the event had none. */
        public readonly ?string $payload,
    ) {
    }

    /** The payload decoded to arrays; null when there is none. */
    public function data(): mixed
    {
        if ($this->payload === null || trim($this->payload) === '') {
            return null;
        }

        try {
            return json_decode($this->payload, true, 512, JSON_THROW_ON_ERROR);
        } catch (\JsonException $e) {
            throw new PermanentJobException("The payload of event '{$this->name}' is not valid JSON.", 0, $e);
        }
    }
}
