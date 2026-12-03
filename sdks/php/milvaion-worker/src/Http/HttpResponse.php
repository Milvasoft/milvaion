<?php

declare(strict_types=1);

namespace Milvasoft\Milvaion\Worker\Http;

/** Status and body of an HTTP answer. @internal */
final class HttpResponse
{
    public function __construct(
        public readonly int $status,
        public readonly string $body = '',
    ) {
    }
}
