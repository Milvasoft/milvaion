<?php

/**
 * Sample worker on the API's worker gateway (PostgreSQL-only mode): it talks to the API over HTTP
 * with an API key and needs no RabbitMQ, Kafka or Redis.
 *
 *     MILVAION_BASE_URL=https://milvaion.example.com \
 *     MILVAION_API_KEY=<api key with the WorkerGateway.Connect permission> \
 *     MILVAION_WORKER_ID=php-http-worker \
 *     php examples/http-worker.php
 */

declare(strict_types=1);

require __DIR__ . '/../vendor/autoload.php';

use Milvasoft\Milvaion\Worker\JobContext;
use Milvasoft\Milvaion\Worker\Worker;
use Milvasoft\Milvaion\Worker\WorkerOptions;

// Reads MILVAION_WORKER_ID and, for the http transport, MILVAION_BASE_URL and MILVAION_API_KEY
// (or MILVAION_HTTP_BASE_URL and MILVAION_HTTP_API_KEY).
$worker = new Worker(WorkerOptions::fromEnv(transport: 'http'));

$worker->job('SdkHttpJob', function (JobContext $ctx): array {
    $ctx->log('SdkHttpJob ran on the PHP SDK over the worker gateway.');

    return ['ok' => true, 'language' => 'php'];
});

$worker->run(); // blocks; SIGTERM or Ctrl+C shuts down gracefully
