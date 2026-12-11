# Deployment Guide

This guide covers deploying Milvaion to production environments using Docker, Kubernetes, and traditional VMs.

## Deployment Checklist

Before going to production, ensure you have:

- PostgreSQL with proper backup strategy
- Redis with persistence enabled (RDB or AOF)
- RabbitMQ with durable queues
- Health checks configured
- Resource limits defined

## Ready-made Compose Files

Two files in `deploy/compose` start Milvaion without any configuration. Each is self-contained.

| File | Services |
|------|----------|
| `standalone.yml` | PostgreSQL and the API. Workers connect over HTTP, see [Worker Gateway](37-worker-gateway.md) |
| `all-in-one.yml` | PostgreSQL, Redis, RabbitMQ, the API and the built-in workers. The command worker runs shell commands and only starts with `--profile command` |
| `split.yml` | Overlay for either file: the dashboard in its own container, the API not published. See [Hosting the Dashboard Apart from the API](#hosting-the-dashboard-apart-from-the-api) |

```bash
docker compose -f standalone.yml up -d
docker compose -f standalone.yml logs api | grep 'setup token'
```

Open `http://localhost:5000` and enter the token. See [First-Run Setup](#first-run-setup).

- All passwords and signing keys are generated on the first start and kept in the `secrets_*` volumes. There are no default passwords. Back these volumes up together with the data: without them the database and the stored secrets cannot be opened.
- Only the API is published, on `127.0.0.1`. `MILVAION_BIND` and `MILVAION_PORT` change that. Put a TLS reverse proxy in front before opening it to a network.
- `MILVAION_VERSION` selects the image version. The standalone mode needs 2.0.0 or later.

## Hosting the Dashboard Apart from the API

By default the API image serves the dashboard too: one address, one container. When the API should not be reachable
from browsers, or the dashboard has to run on another server, use the `milvasoft/milvaion-ui` image (2.5.0 and later).
It is nginx with the dashboard in it, runs as UID 101 on port 8080, and works with a read-only root filesystem.

Two ways to use it:

| | The ui container forwards to the API | The browser calls the API directly |
|---|---|---|
| Set on the ui container | `MILVAION_API_UPSTREAM=http://<api-host>:5000` | `MILVAION_API_URL=https://api.example.com` |
| API reachable from browsers | No, only from the ui container | Yes, on its own address |
| CORS on the API | Not needed (same origin) | Allow the dashboard's origin under `Cors` |
| Webhooks, MCP | Forwarded through the ui address | On the API's address |

The first one is the usual choice: only the dashboard is published, and the API stays on a private network.

**Docker Compose.** `split.yml` is an overlay for either compose file. The API loses its published port and the ui
container is published on `MILVAION_UI_PORT` (8080):

```bash
MILVAION_VERSION=2.5.0 docker compose -f standalone.yml -f split.yml up -d
```

**Two servers.** Run the API where it can reach PostgreSQL, published only on a private interface, and the ui container
on the public server:

```bash
docker run -d -p 443:8080 -e MILVAION_API_UPSTREAM=http://10.0.0.12:5000 milvasoft/milvaion-ui:2.5.0
```

Put TLS in front of the ui container as usual. On the API set:

- `MilvaionConfig__Ui__Enabled=false`: the API stops serving the dashboard and answers only its own routes.
- `MilvaionConfig__ForwardedHeaders__KnownProxies__0=<address of the ui server>` (or `KnownNetworks`), so the activity
  log and the rate limits see the browser's address, not the proxy's.

Settings of the ui container:

| Variable | Default | |
|---|---|---|
| `MILVAION_BASE_PATH` | empty | Prefix the dashboard is served under. Must equal the API's `MilvaionConfig:BasePath` when forwarding. |
| `MILVAION_API_UPSTREAM` | empty | Scheme, host and port of the API. The path is passed on unchanged. |
| `MILVAION_API_URL` | empty | Public address of the API, when the browser calls it directly. |
| `MILVAION_PROXY_HOOKS` | `true` | Forward workflow webhooks (`/hooks/...`). |
| `MILVAION_PROXY_MCP` | `true` | Forward the MCP endpoint (`/mcp`). |
| `MILVAION_PROXY_METRICS` | `false` | `/api/metrics` is not forwarded: every call through the proxy would come from an allowed network. Let Prometheus scrape the API directly. |
| `MILVAION_MAX_BODY_SIZE` | `0` | Largest request body passed on (nginx size). `0` leaves the limit to the API. |
| `MILVAION_SECURITY_HEADERS` | `true` | X-Frame-Options, frame-ancestors, nosniff and Referrer-Policy on the dashboard. |

The ui container resolves the API's address per request, so it starts before the API and follows a moved address.
`/healthz` answers 200 for health checks.

Workers: HTTP workers can use the ui address too (the gateway is under `/api`). gRPC workers and Prometheus connect to
the API itself, so give them a private route to it.

## First-Run Setup

When the database is created without `MILVAION_ROOT_PASSWORD`, there is no password at all. The API prints a setup token to its console instead, and the dashboard opens the setup page:

1. The token and the password of `rootuser`.
2. Title and subtitle of the dashboard. Both are optional.
3. Links to single sign-on, notification channels and AI connections. Each can be done later.

- The token works once, and only while there is no administrator. The database holds its hash only.
- It is printed once per start. A restart prints a new one, and the old one stops working. With several API instances, the token of the one that started last counts.
- Attempts are limited per client address by `MilvaionConfig__RateLimiting__SetupPermitPerMinute` (default 10). The limit cannot be turned off.
- Until setup is finished, whoever can read the console log and reach the dashboard can become the administrator.

With `MILVAION_ROOT_PASSWORD` set, the password is applied when the database is created and there is no setup page. Setting it later has no effect.

## Docker Compose (Simple Production)

For single-server or small deployments:

### docker-compose.prod.yml

```yaml
version: '3.8'

services:
  postgres:
    image: postgres:16-alpine
    container_name: milvaion-postgres
    restart: always
    environment:
      POSTGRES_DB: MilvaionDb
      POSTGRES_USER: milvaion
      POSTGRES_PASSWORD_FILE: /run/secrets/db_password
    secrets:
      - db_password
    volumes:
      - postgres_data:/var/lib/postgresql/data
      - ./backups:/backups
    healthcheck:
      test: ["CMD-SHELL", "pg_isready -U milvaion -d MilvaionDb"]
      interval: 10s
      timeout: 5s
      retries: 5

  redis:
    image: redis:7-alpine
    container_name: milvaion-redis
    restart: always
    command: redis-server --appendonly yes --requirepass ${REDIS_PASSWORD}
    volumes:
      - redis_data:/data
    healthcheck:
      test: ["CMD", "redis-cli", "-a", "${REDIS_PASSWORD}", "ping"]
      interval: 10s
      timeout: 5s
      retries: 5

  rabbitmq:
    image: rabbitmq:3-management-alpine
    container_name: milvaion-rabbitmq
    restart: always
    environment:
      RABBITMQ_DEFAULT_USER: milvaion
      RABBITMQ_DEFAULT_PASS_FILE: /run/secrets/rabbitmq_password
    secrets:
      - rabbitmq_password
    volumes:
      - rabbitmq_data:/var/lib/rabbitmq
    healthcheck:
      test: ["CMD", "rabbitmqctl", "status"]
      interval: 30s
      timeout: 10s
      retries: 5

  milvaion-api:
    image: milvasoft/milvaion-api:1.0.0
    container_name: milvaion-api
    restart: always
    ports:
      - "5000:5000"
    environment:
      - ASPNETCORE_ENVIRONMENT=Production
      - ConnectionStrings__DefaultConnectionString=Host=postgres;Port=5432;Database=MilvaionDb;Username=milvaion;Password=${DB_PASSWORD}
      - MilvaionConfig__Redis__ConnectionString=redis:6379
      - MilvaionConfig__Redis__Password=${REDIS_PASSWORD}
      - MilvaionConfig__RabbitMQ__Host=rabbitmq
      - MilvaionConfig__RabbitMQ__Username=milvaion
      - MilvaionConfig__RabbitMQ__Password=${RABBITMQ_PASSWORD}
      - MILVAION_ROOT_PASSWORD=admin
      - MILVA_ENV=prod
    depends_on:
      postgres:
        condition: service_healthy
      redis:
        condition: service_healthy
      rabbitmq:
        condition: service_healthy
    healthcheck:
      test: ["CMD", "curl", "-f", "http://localhost:5000/api/v1/healthcheck/live"]
      interval: 30s
      timeout: 10s
      retries: 3

  email-worker:
    image: my-company/email-worker:1.0.0
    restart: always
    deploy:
      replicas: 3
    environment:
      - Worker__WorkerId=email-worker
      - Worker__MaxParallelJobs=20
      - Worker__RabbitMQ__Host=rabbitmq
      - Worker__RabbitMQ__Username=milvaion
      - Worker__RabbitMQ__Password=${RABBITMQ_PASSWORD}
      - Worker__Redis__ConnectionString=redis:6379,password=${REDIS_PASSWORD}
    depends_on:
      - milvaion-api

secrets:
  db_password:
    file: ./secrets/db_password.txt
  rabbitmq_password:
    file: ./secrets/rabbitmq_password.txt

volumes:
  postgres_data:
  redis_data:
  rabbitmq_data:
```

### Deploy Commands

```bash
# Create secrets
mkdir -p secrets
echo "your-secure-db-password" > secrets/db_password.txt
echo "your-secure-rabbitmq-password" > secrets/rabbitmq_password.txt

# Create .env file
cat > .env << EOF
DB_PASSWORD=your-secure-db-password
REDIS_PASSWORD=your-secure-redis-password
RABBITMQ_PASSWORD=your-secure-rabbitmq-password
EOF

# Deploy
docker compose -f docker-compose.prod.yml up -d

# Scale workers
docker compose -f docker-compose.prod.yml up -d --scale email-worker=5
```

---

## Kubernetes Deployment

The quickest way onto Kubernetes is the official Helm chart, which covers the API, the built-in workers, Ingress,
secrets and probes. See [Installing on Kubernetes with Helm](28-kubernetes-helm.md).

The manifests below show the same pieces written by hand, for clusters where Helm is not an option:

### Namespace and Secrets

```yaml
# namespace.yaml
apiVersion: v1
kind: Namespace
metadata:
  name: milvaion

---
# secrets.yaml
apiVersion: v1
kind: Secret
metadata:
  name: milvaion-secrets
  namespace: milvaion
type: Opaque
stringData:
  db-password: "your-secure-db-password"
  redis-password: "your-secure-redis-password"
  rabbitmq-password: "your-secure-rabbitmq-password"
```

### API Deployment

```yaml
# api-deployment.yaml
apiVersion: apps/v1
kind: Deployment
metadata:
  name: milvaion-api
  namespace: milvaion
spec:
  replicas: 2
  selector:
    matchLabels:
      app: milvaion-api
  template:
    metadata:
      labels:
        app: milvaion-api
    spec:
      containers:
        - name: api
          image: milvasoft/milvaion-api:1.0.0
          ports:
            - containerPort: 5000
          env:
            - name: ASPNETCORE_ENVIRONMENT
              value: "Production"
            - name: ConnectionStrings__DefaultConnectionString
              valueFrom:
                secretKeyRef:
                  name: milvaion-secrets
                  key: db-connection-string
            - name: MilvaionConfig__Redis__ConnectionString
              value: "redis.milvaion.svc:6379"
            - name: MilvaionConfig__Redis__Password
              valueFrom:
                secretKeyRef:
                  name: milvaion-secrets
                  key: redis-password
            - name: MilvaionConfig__RabbitMQ__Host
              value: "rabbitmq.milvaion.svc"
            - name: MilvaionConfig__RabbitMQ__Password
              valueFrom:
                secretKeyRef:
                  name: milvaion-secrets
                  key: rabbitmq-password
          resources:
            requests:
              memory: "256Mi"
              cpu: "250m"
            limits:
              memory: "1Gi"
              cpu: "1000m"
          livenessProbe:
            httpGet:
              path: /api/v1/healthcheck/live
              port: 5000
            initialDelaySeconds: 30
            periodSeconds: 10
          readinessProbe:
            httpGet:
              path: /api/v1/healthcheck/ready
              port: 5000
            initialDelaySeconds: 10
            periodSeconds: 5

---
apiVersion: v1
kind: Service
metadata:
  name: milvaion-api
  namespace: milvaion
spec:
  selector:
    app: milvaion-api
  ports:
    - port: 80
      targetPort: 5000
  type: ClusterIP
```

### Worker Deployment

```yaml
# worker-deployment.yaml
apiVersion: apps/v1
kind: Deployment
metadata:
  name: email-worker
  namespace: milvaion
spec:
  replicas: 3
  selector:
    matchLabels:
      app: email-worker
  template:
    metadata:
      labels:
        app: email-worker
    spec:
      containers:
        - name: worker
          image: my-company/email-worker:1.0.0
          env:
            - name: Worker__WorkerId
              value: "email-worker"
            - name: Worker__MaxParallelJobs
              value: "20"
            - name: Worker__RabbitMQ__Host
              value: "rabbitmq.milvaion.svc"
            - name: Worker__RabbitMQ__Password
              valueFrom:
                secretKeyRef:
                  name: milvaion-secrets
                  key: rabbitmq-password
            - name: Worker__Redis__ConnectionString
              value: "redis.milvaion.svc:6379"
          resources:
            requests:
              memory: "128Mi"
              cpu: "100m"
            limits:
              memory: "512Mi"
              cpu: "500m"
          livenessProbe:
            exec:
              command: ["cat", "/tmp/healthy"]
            initialDelaySeconds: 30
            periodSeconds: 10
```

### Horizontal Pod Autoscaler

```yaml
# hpa.yaml
apiVersion: autoscaling/v2
kind: HorizontalPodAutoscaler
metadata:
  name: email-worker-hpa
  namespace: milvaion
spec:
  scaleTargetRef:
    apiVersion: apps/v1
    kind: Deployment
    name: email-worker
  minReplicas: 2
  maxReplicas: 10
  metrics:
    - type: Resource
      resource:
        name: cpu
        target:
          type: Utilization
          averageUtilization: 70
```

---

## Health Checks

### API Endpoints

| Endpoint | Purpose |
|----------|---------|
| `/api/v1/healthcheck/live` | Liveness probe (is the process running?) |
| `/api/v1/healthcheck/ready` | Readiness probe (are dependencies healthy?) |
| `/api/v1/healthcheck/startup` | Startup probe |
| `/api/v1/healthcheck` | Simple check, answers `"Ok"` |

### Worker Health

Console workers don't expose HTTP endpoints. Options:

**Option 1: File-based health check**

With `Worker:HealthCheck:Enabled` set to `true`, the SDK writes `/tmp/live` and `/tmp/ready` while the worker is alive and connected:

```yaml
livenessProbe:
  exec:
    command: ["test", "-f", "/tmp/live"]
readinessProbe:
  exec:
    command: ["test", "-f", "/tmp/ready"]
```

**Option 2: Use API Worker template**

The `milvaion-api-worker` template exposes HTTP endpoints:

```yaml
livenessProbe:
  httpGet:
    path: /health
    port: 8080
```

---

## Resource Recommendations

### API Server

| Workload | CPU | Memory | Replicas |
|----------|-----|--------|----------|
| Small (&lt;1K jobs/day) | 250m | 512Mi | 1 |
| Medium (1K-10K jobs/day) | 500m | 2Gi | 1 |
| Large (>10K jobs/day) | 1000m | 4Gi | 1 |

### Workers

| Job Type | CPU | Memory | Concurrency |
|----------|-----|--------|-------------|
| I/O-bound (email, API calls) | 100m | 128Mi | 50-100 |
| CPU-bound (reports, processing) | 500m | 512Mi | 2-5 |
| Memory-intensive (data analysis) | 250m | 2Gi | 1-2 |

### Infrastructure

| Component | Production Recommendation |
|-----------|---------------------------|
| PostgreSQL | 2 CPU, 4GB RAM, SSD storage |
| Redis | 1 CPU, 2GB RAM, persistence enabled |
| RabbitMQ | 2 CPU, 2GB RAM, durable queues |

---

## Logging in Workers

### Structured Logging

Configure JSON logging for production:

```json
{
  "Serilog": {
    "Using": ["Serilog.Sinks.Console"],
    "MinimumLevel": "Information",
    "WriteTo": [
      {
        "Name": "Console",
        "Args": {
          "formatter": "Serilog.Formatting.Json.JsonFormatter, Serilog"
        }
      }
    ],
    "Enrich": ["FromLogContext", "WithMachineName", "WithThreadId"]
  }
}
```

### Centralized Logging

Send logs to ELK, Seq, or cloud logging:

```csharp
// Program.cs
builder.Host.UseSerilog((context, config) =>
{
    config
        .ReadFrom.Configuration(context.Configuration)
        .WriteTo.Seq("http://seq.internal:5341")
        .Enrich.WithProperty("Service", "email-worker")
        .Enrich.WithProperty("Environment", context.HostingEnvironment.EnvironmentName);
});
```

---

## Backup Strategy

### PostgreSQL

```bash
# Daily backup script
#!/bin/bash
BACKUP_DIR="/backups"
TIMESTAMP=$(date +%Y%m%d_%H%M%S)
pg_dump -h localhost -U milvaion MilvaionDb | gzip > $BACKUP_DIR/milvaion_$TIMESTAMP.sql.gz

# Keep last 7 days
find $BACKUP_DIR -name "*.sql.gz" -mtime +7 -delete
```

### Redis

Enable persistence in `redis.conf`:

```conf
# RDB snapshots
save 900 1
save 300 10
save 60 10000

# AOF for durability
appendonly yes
appendfsync everysec
```

---

## Security Checklist

- All passwords are in secrets, not config files
- TLS enabled for all external connections
- Database accessible only from API server
- Redis/RabbitMQ not exposed publicly
- API behind load balancer/reverse proxy
- Rate limiting on API endpoints
- Audit logging enabled
- Regular security updates

---

## What's Next?

- **[Reliability](08-reliability.md)** - Retry, DLQ, and error handling
- **[Scaling](09-scaling.md)** - Horizontal scaling strategies
- **[Monitoring](10-monitoring.md)** - Metrics and alerting
