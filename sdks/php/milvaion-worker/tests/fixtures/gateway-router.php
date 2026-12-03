<?php

/**
 * Router of the PHP built-in web server (php -S) that HttpTransportTest starts as a stand-in for
 * the worker gateway. It echoes the request back as JSON. settle answers 409 and heartbeat 401,
 * like a gateway that has lost a lease or refuses a key.
 */

declare(strict_types=1);

$path = (string) (parse_url((string) ($_SERVER['REQUEST_URI'] ?? '/'), PHP_URL_PATH) ?: '/');
$name = substr($path, (int) strrpos($path, '/') + 1);

$status = match ($name) {
    'settle' => 409,
    'heartbeat' => 401,
    default => 200,
};

http_response_code($status);
header('Content-Type: application/json; charset=utf-8');

echo json_encode([
    'method' => $_SERVER['REQUEST_METHOD'] ?? '',
    'path' => $path,
    'query' => $_SERVER['QUERY_STRING'] ?? '',
    'apiKey' => $_SERVER['HTTP_X_APIKEY'] ?? null,
    'contentType' => $_SERVER['CONTENT_TYPE'] ?? $_SERVER['HTTP_CONTENT_TYPE'] ?? null,
    'body' => file_get_contents('php://input'),
    'message' => $status >= 400 ? "refused {$name}" : null,
]);
