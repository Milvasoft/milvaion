---
id: worker-transports
title: "Choosing a Worker Transport"
sidebar_label: "Worker Transports"
sidebar_position: 136
description: "When to connect Milvaion workers directly to RabbitMQ or Kafka, over the HTTP worker gateway, or over one gRPC stream."
keywords: [milvaion worker transport, grpc worker, http worker gateway, rabbitmq, kafka, http2, nginx grpc, ingress grpc]
---

# Choosing a Worker Transport

A .NET worker reaches Milvaion in one of three ways, chosen with `Worker:Transport:Type`:

| | Direct (`RabbitMQ`, `Kafka`) | `Http` | `Grpc` |
|---|---|---|---|
| Worker connects to | The broker and Redis | The API, HTTPS | The API, HTTPS (HTTP/2), one stream |
| API transport | The same broker | `Postgres`, or `RabbitMQ` with `AllowHttp` | `Postgres` or `RabbitMQ` |
| Credentials on the worker | Broker and Redis passwords | An API key | An API key |
| Ports to open from the worker | Broker (5672/9092) and Redis (6379) | 443 | 443 |
| Job delivery | Pushed by the broker | Long polls (up to 30 s each) | Pushed on the stream |
| Cancellations | Redis Pub/Sub | Long polls | Pushed on the stream |
| Requests per idle worker | None | About 2 every 20 s | None (keepalive pings only) |
| Proxy requirements | None | Any HTTP/1.1 proxy | HTTP/2 end to end (see below) |
| External schedulers (Quartz, Hangfire) | Yes | Yes | Yes (events go over HTTP) |

**Choose Direct** when workers run next to the broker: the same cluster or network, high throughput, external schedulers.
This is the default and does not change.

**Choose Http** when workers run somewhere else (another cloud, a customer site, a laptop) and only HTTPS may leave
that network, or a proxy on the way speaks HTTP/1.1 only. It works through anything that passes HTTPS.

**Choose Grpc** in the same situations as Http, when the path to the API supports HTTP/2 and you want jobs and
cancellations to arrive at once instead of on the next poll, with fewer requests and connections. Every worker instance
keeps one stream open.

Http and Grpc are served by the same [worker gateway](37-worker-gateway.md) in the API: the same API key permission
(`WorkerGateway.Connect`), project scoping, registration, leases, fencing, retries and dead letters. Only the transport
differs, so a worker can switch between them by configuration alone, and both kinds can serve one project at once.

## Enabling the gRPC gateway on the API

The gRPC endpoint is off by default. It works when the API runs on the PostgreSQL transport or on RabbitMQ; on Kafka it
answers `UNAVAILABLE`.

```json
"MilvaionConfig": { "Transport": { "Type": "Postgres" } },
"WorkerGateway": {
  "Grpc": { "Enabled": true }
}
```

| Setting (`WorkerGateway:Grpc:`) | Default | Description |
|---|---|---|
| `Enabled` | `false` | Maps the endpoint `/milvaion.worker.v1.WorkerGateway/` (under `MilvaionConfig:BasePath`, if set) |
| `MaxMessageBytes` | `16777216` | Largest frame, received or sent. A larger job body or log batch ends the stream |
| `MaxStreamMinutes` | `30` | The API ends a stream after this long (plus up to 10 %), and the worker reconnects and is authenticated again, so a revoked key does not keep a stream open. `0` = never |
| `LeaseWaitSeconds` | `20` | How long one lease request waits on the queue before it is made again (1 to 30) |
| `CancellationWaitSeconds` | `20` | How long one wait for cancellations lasts (1 to 30) |
| `DrainGraceSeconds` | `10` | After a drain (shutdown or maximum age), how long settlements and status updates of the stream are still served |
| `HelloTimeoutSeconds` | `30` | How long a new stream may take to send its first frame |
| `MaxCreditsPerStream` | `1000` | Most free slots one worker instance may offer |

The contract is `Protos/worker_gateway.proto` in the `Milvasoft.Milvaion.Sdk` package, so workers in other languages can
generate a client from it.

## Switching a worker to gRPC

```json
"Worker": {
  "WorkerId": "email-worker",
  "Transport": { "Type": "Grpc" },
  "Grpc": {
    "Endpoint": "https://milvaion.example.com",
    "ApiKey": "<api key>"
  }
}
```

As environment variables: `Worker__Transport__Type=Grpc`, `Worker__Grpc__Endpoint=https://milvaion.example.com`,
`Worker__Grpc__ApiKey=<api key>`. The worker then uses no broker and no Redis; other `Worker` settings stay as they are.

| Setting (`Worker:Grpc:`) | Default | Description |
|---|---|---|
| `Endpoint` | - | Address of the API, with its base path if it has one |
| `ApiKey` | - | API key with `WorkerGateway.Connect`. Pass it as `Worker__Grpc__ApiKey`, not in a committed file |
| `AllowInsecure` | `false` | Allows an `http://` endpoint (HTTP/2 without TLS). Local development only: the key travels in clear text |
| `AcceptAnyServerCertificate` | `false` | Accepts a self-signed certificate. Local development only |
| `KeepAlivePingSeconds` | `30` | HTTP/2 ping interval. Keeps proxies from closing an idle stream and finds a dead connection. `0` turns pings off |
| `KeepAlivePingTimeoutSeconds` | `20` | How long a ping may go unanswered before the connection is dropped and rebuilt |
| `MaxMessageBytes` | `16777216` | Largest frame. Keep it at or below the API's `MaxMessageBytes` |
| `RequestTimeoutSeconds` | `30` | How long a request on the stream (a settlement, a status batch) waits for its answer, including a reconnection |
| `ReconnectInitialDelayMs` | `500` | Ceiling of the first reconnection delay |
| `ReconnectMaxDelaySeconds` | `30` | Ceiling of every reconnection delay. Delays double up to it, with full jitter |
| `FallbackToHttp` | `false` | Uses the HTTP gateway when the endpoint does not speak gRPC |
| `FallbackBaseUrl` | `Endpoint` | Base address of the HTTP gateway for the fallback |
| `FallbackAfterAttempts` | `3` | Attempts that look like "not a gRPC endpoint" before falling back |

### How the stream works

1. The worker opens `Connect` with its key in the `x-apikey` metadata and sends `Hello`: its registration, its free
   slots (credits), the job types at their limit and, after a reconnect, the occurrences still running.
2. The API registers the worker as `POST register` would and answers `Welcome` with the lease time.
3. The API leases jobs for the worker's queue, never more than its credits, and pushes each as a `JobDispatch`. Every
   slot that frees up on the worker becomes a new credit. A job type that reaches its limit is excluded from dispatch
   at once.
4. Status updates (batched), logs, heartbeats, renewals and settlements go up the same stream and are answered in order.
   An answer is an `Ack`, with the HTTP status the HTTP gateway would have sent mapped to a gRPC code name
   (`PERMISSION_DENIED`, `FAILED_PRECONDITION` for a lost lease, ...).
5. Cancellations of the worker's occurrences are pushed the moment they happen.
6. On shutdown, or when the stream reaches `MaxStreamMinutes`, the API sends `Drain`: it dispatches nothing more and
   still answers for `DrainGraceSeconds`, and the worker opens a new stream (to another replica, behind a load balancer).
   A worker that stops sends `Drain` itself; jobs that reach it afterwards go back to the queue at once.

### Failures and fallback

- **Lost connection**: the worker reconnects with exponential backoff and full jitter. Requests waiting for an answer
  fail with a transient error and are sent again by the outbox and the settlement retries. Leases of running jobs keep
  being renewed on the new stream; a job whose lease expired meanwhile is handled like on HTTP (fencing, redelivery).
- **Key refused** (`UNAUTHENTICATED`, `PERMISSION_DENIED`): the worker fails its startup check, as with HTTP. A key revoked
  later ends the stream at the next reconnection.
- **Endpoint that is not gRPC** (gateway disabled, an SPA page, a proxy that answers HTTP/1.1 only): with
  `FallbackToHttp` the worker switches to the HTTP gateway for the rest of its life and logs a warning; without it, it
  keeps retrying and logging. Network errors never cause a fallback, because the HTTP gateway would not be reachable either.
- **Different numbers of replicas**: any API replica can serve any stream. On PostgreSQL leases live in the database, so
  a stream that moves to another replica keeps its jobs. On RabbitMQ a job stays with the replica that delivered it: if
  the stream moves, the worker's next renewal reports the job lost, the run stops and the job is delivered again.

## Gateway on RabbitMQ

With `MilvaionConfig:Transport:Type=RabbitMQ` (and Redis for coordination) the gateway works as a bridge. For each
gateway worker the API does what a direct worker would do:

- **Queues**: on registration it declares the worker's job queues, bound to the jobs exchange with the worker's routing
  patterns, and the dead letter queue, exactly as the SDK's job consumers do. A routing pattern that does not start with
  the worker's own id, or uses `#`, is replaced with the default `{workerId}.{jobname}.*`, so a key can only receive its
  own worker's jobs. The registration that reaches the scheduler carries the patterns the gateway consumes.
- **Jobs**: while a lease request (or a gRPC stream's credits) waits, the API consumes those queues on the worker's
  behalf with a prefetch equal to the credits, so the broker never sends more than the worker has free slots for. A job
  whose occurrence is not of the key's project fails and is dead-lettered instead of handed out.
- **Settlement**: ack acknowledges the message, requeue rejects it back to its queue, retry waits out the delay and then
  republishes it to the job's queue with `x-retry-count` (as a direct worker does), dead letter publishes it to the dead
  letter exchange with the exception and status.
- **Leases**: a job not renewed within `WorkerGateway:RabbitMQ:LeaseSeconds` (default 60) goes back to its queue and is
  delivered again. So does every job of a worker instance when its channel closes or the API stops. Messages delivered for
  an instance whose gRPC stream ended, and not yet handed to it, go back at once.
- **Statuses, logs, heartbeats, registrations** are published to the same queues direct workers publish to. Cancellations
  come from the Redis cancellation channel. When a heartbeat finds that the scheduler no longer knows the instance (Redis
  lost its data), the API registers it again.

| Setting (`WorkerGateway:RabbitMQ:`) | Default | Description |
|---|---|---|
| `LeaseSeconds` | `60` | How long a handed-out job stays reserved without a renewal |
| `AllowHttp` | `false` | Lets HTTP workers use the bridge. A worker's messages stay on the replica that delivered them, so use it with one API replica or with sticky sessions per worker. gRPC workers keep one stream and need nothing of the kind |
| `UnclaimedReleaseSeconds` | `5` | Messages delivered for an instance and not taken by a request within this time go back to the queue |
| `PresenceCheckSeconds` | `30` | How often a heartbeat checks that the scheduler still knows the instance |

## HTTP/2 between the worker and the API

gRPC needs HTTP/2 on every hop. HTTPS on 443 negotiates it with ALPN, so most setups need only the proxy settings below.

### Kestrel

Kestrel serves HTTP/1.1 and HTTP/2 on a TLS endpoint by default. Without TLS (the API behind a proxy that terminates it),
HTTP/2 needs an endpoint that speaks HTTP/2 only, because cleartext HTTP/2 cannot be negotiated. Defining endpoints
replaces `ASPNETCORE_URLS`, so list the normal one too:

```bash
Kestrel__Endpoints__Http__Url=http://+:8080
Kestrel__Endpoints__Grpc__Url=http://+:8081
Kestrel__Endpoints__Grpc__Protocols=Http2
# Optional: the API's own keepalive pings and idle limits
Kestrel__Limits__Http2__KeepAlivePingDelay=00:00:30
Kestrel__Limits__Http2__KeepAlivePingTimeout=00:00:20
```

Point the proxy's gRPC route at port 8081. With TLS on Kestrel itself, one port serves both.

### nginx

```nginx
server {
    listen 443 ssl;
    http2 on;                       # nginx 1.25.1+; older: listen 443 ssl http2;

    # gRPC worker gateway (add the base path in front if the API has one)
    location /milvaion.worker.v1.WorkerGateway/ {
        grpc_pass grpc://milvaion-api:8081;   # the Http2-only Kestrel endpoint; grpcs:// if Kestrel has TLS
        grpc_read_timeout 1h;                 # a stream is open for MaxStreamMinutes; the default 60s would cut idle ones
        grpc_send_timeout 1h;
        client_body_timeout 1h;
        grpc_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        grpc_set_header X-Forwarded-Proto $scheme;
    }

    location / {
        proxy_pass http://milvaion-api:8080;
    }
}
```

Keep `grpc_read_timeout` above `MaxStreamMinutes`. The worker's HTTP/2 pings end at nginx and do not reach the API, so
on an idle stream nginx reads nothing from the API and, with the default of 60 seconds, closes it every minute.
`proxy_buffering` does not apply to `grpc_pass`.

### Kubernetes ingress-nginx

Use a second Ingress for the gRPC path, since the backend protocol is per Ingress:

```yaml
apiVersion: networking.k8s.io/v1
kind: Ingress
metadata:
  name: milvaion-grpc
  annotations:
    nginx.ingress.kubernetes.io/backend-protocol: "GRPC"      # "GRPCS" if Kestrel has TLS
    nginx.ingress.kubernetes.io/proxy-read-timeout: "3600"
    nginx.ingress.kubernetes.io/proxy-send-timeout: "3600"
    nginx.ingress.kubernetes.io/server-snippet: |
      grpc_read_timeout 3600s;
      grpc_send_timeout 3600s;
spec:
  ingressClassName: nginx
  tls:
    - hosts: [milvaion.example.com]
      secretName: milvaion-tls
  rules:
    - host: milvaion.example.com
      http:
        paths:
          - path: /milvaion.worker.v1.WorkerGateway
            pathType: Prefix
            backend:
              service:
                name: milvaion-api
                port:
                  number: 8081     # the Http2-only endpoint
```

ingress-nginx needs TLS on the Ingress for gRPC: clients negotiate HTTP/2 through ALPN.

### Other proxies and load balancers

- **Traefik**: point the route at a service with `scheme: h2c` (or `https` with TLS on Kestrel).
- **Envoy, Istio**: name the service port `grpc` or `http2`, or set `appProtocol: grpc`.
- **AWS ALB**: a target group with protocol version `gRPC`. An NLB in TCP mode passes the stream through unchanged (TLS then ends on Kestrel).
- **Other cloud load balancers**: check that they pass HTTP/2 to the backend before choosing Grpc, or set `FallbackToHttp`.
- **Cloudflare**: turn on gRPC under Network.
- Any proxy: idle timeouts must be longer than `KeepAlivePingSeconds`, and connection draining should give streams at
  least `DrainGraceSeconds`.

When a proxy on the way cannot pass HTTP/2, use `Http`, or set `FallbackToHttp` so the workers find out on their own.
