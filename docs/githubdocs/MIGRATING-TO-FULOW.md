# Migrating from Milvaion to Fulow

Milvaion is now **Fulow** (fulow.dev). Every name changed, including the names the API and the workers use to talk to each other. Upgrade the API and **all** workers together: a Milvaion worker cannot talk to a Fulow API and the reverse.

## What changed

| Before | After |
|---|---|
| Docker images `milvasoft/milvaion-*` | `milvasoft/fulow-*` |
| NuGet `Milvasoft.Milvaion.Sdk*`, `Milvasoft.Templates.Milvaion` | `Milvasoft.Fulow.Sdk*`, `Milvasoft.Templates.Fulow` |
| npm, PyPI, Maven, Go, Rust, PHP, Ruby SDK packages `milvaion*` | `fulow*` |
| Helm chart `ghcr.io/milvasoft/charts/milvaion` | `ghcr.io/milvasoft/charts/fulow` |
| Environment variables `MILVAION_*` | `FULOW_*` |
| Configuration section `Milvaion` (env `Milvaion__...`) | `Fulow` (env `Fulow__...`) |
| Redis keys, RabbitMQ queues and exchanges, HTTP headers (`x-milvaion-*`), output markers (`::milvaion-output::`) | `fulow` versions |
| Compose defaults: database `MilvaionDb`, project and container names `milvaion*` | `FulowDb`, `fulow*` |
| Kubernetes resources and labels `milvaion*` | `fulow*` |

## Steps

1. Stop the API and all workers. Let running jobs finish first: messages left in the old queues are not read by Fulow.
2. Keep your data. The compose files now default to the database `FulowDb`. Either set the old name back in your connection string and `POSTGRES_DB`, or rename it (`ALTER DATABASE "MilvaionDb" RENAME TO "FulowDb";`). Compose names volumes after the project, so start the new stack with your old project name (`docker compose -p <old name>`) or copy the volumes.
3. Rename your settings: `MILVAION_*` to `FULOW_*`, `Milvaion__*` to `Fulow__*`.
4. Change image names and package references, then start the API and the workers.
5. Redis caches rebuild themselves; nothing to move.
