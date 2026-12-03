<?php

declare(strict_types=1);

namespace Milvasoft\Milvaion\Worker\Http;

/**
 * HTTP client on PHP's built-in http:// and https:// stream wrappers, so the HTTP transport needs
 * no extension (not even ext-curl) and no package. One connection per request; TLS certificates
 * are verified with the system roots. Redirects are not followed.
 *
 * @internal
 */
final class StreamHttpClient implements HttpClient
{
    public function request(string $method, string $url, array $headers, ?string $body, float $timeout): HttpResponse
    {
        $lines = [];

        foreach ($headers as $name => $value) {
            $lines[] = "{$name}: {$value}";
        }

        $http = [
            'method' => $method,
            'header' => implode("\r\n", $lines),
            'protocol_version' => 1.1,
            // Return 4xx and 5xx answers instead of failing, so their status can be read.
            'ignore_errors' => true,
            'follow_location' => 0,
            'max_redirects' => 1,
            'timeout' => max(0.1, $timeout),
        ];

        if ($body !== null) {
            $http['content'] = $body;
        }

        $context = stream_context_create(['http' => $http]);
        $warning = null;

        set_error_handler(static function (int $level, string $message) use (&$warning): bool {
            $warning = $message;

            return true;
        });

        try {
            $stream = fopen($url, 'rb', false, $context);

            if ($stream === false) {
                throw new GatewayException('No answer: ' . self::reason($warning));
            }

            try {
                $content = stream_get_contents($stream);
                $meta = stream_get_meta_data($stream);
            } finally {
                fclose($stream);
            }
        } finally {
            restore_error_handler();
        }

        if (!empty($meta['timed_out'])) {
            throw new GatewayException('No answer in time.');
        }

        if ($content === false) {
            throw new GatewayException('The answer could not be read: ' . self::reason($warning));
        }

        $status = self::status(is_array($meta['wrapper_data'] ?? null) ? $meta['wrapper_data'] : []);

        if ($status === null) {
            throw new GatewayException('The answer is not valid HTTP.');
        }

        return new HttpResponse($status, $content);
    }

    /**
     * The status of the last response head (a 100 Continue head may come first).
     *
     * @param array<mixed> $lines
     */
    public static function status(array $lines): ?int
    {
        $status = null;

        foreach ($lines as $line) {
            if (is_string($line) && preg_match('#^HTTP/\S+\s+(\d{3})#', $line, $match)) {
                $status = (int) $match[1];
            }
        }

        return $status;
    }

    private static function reason(?string $warning): string
    {
        if ($warning === null || $warning === '') {
            return 'unknown error';
        }

        // "fopen(https://host/...): Failed to open stream: Connection refused" -> the part after the last ": "
        $position = strrpos($warning, ': ');

        return $position === false ? $warning : substr($warning, $position + 2);
    }
}
