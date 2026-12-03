<?php

declare(strict_types=1);

namespace Milvasoft\Milvaion\Worker\Http;

/**
 * Sends one HTTP request. The worker uses StreamHttpClient; tests use an in-memory fake.
 *
 * @internal
 */
interface HttpClient
{
    /**
     * Sends a request and returns the answer whatever its status. Throws GatewayException with
     * status 0 when no answer arrived (connection refused, timeout, invalid answer).
     * Redirects must not be followed: they would send the API key to another address.
     *
     * @param array<string, string> $headers
     * @param float $timeout Seconds to wait for the answer.
     */
    public function request(string $method, string $url, array $headers, ?string $body, float $timeout): HttpResponse;
}
