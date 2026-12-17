<?php

/**
 * Sample worker on the API's worker gateway (PostgreSQL-only mode): it talks to the API over HTTP
 * with an API key and needs no RabbitMQ, Kafka or Redis.
 *
 *     FULOW_BASE_URL=https://fulow.example.com \
 *     FULOW_API_KEY=<api key with the WorkerGateway.Connect permission> \
 *     FULOW_WORKER_ID=php-http-worker \
 *     php examples/http-worker.php
 */

declare(strict_types=1);

require __DIR__ . '/../vendor/autoload.php';

use Milvasoft\Fulow\Worker\JobContext;
use Milvasoft\Fulow\Worker\Worker;
use Milvasoft\Fulow\Worker\WorkerOptions;

// Reads FULOW_WORKER_ID and, for the http transport, FULOW_BASE_URL and FULOW_API_KEY
// (or FULOW_HTTP_BASE_URL and FULOW_HTTP_API_KEY).
$worker = new Worker(WorkerOptions::fromEnv(transport: 'http'));

$worker->job('SdkHttpJob', function (JobContext $ctx): array {
    $ctx->log('SdkHttpJob ran on the PHP SDK over the worker gateway.');

    return ['ok' => true, 'language' => 'php'];
});

$worker->run(); // blocks; SIGTERM or Ctrl+C shuts down gracefully
