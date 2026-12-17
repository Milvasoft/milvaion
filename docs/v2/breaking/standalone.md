# Breaking changes: standalone stream

- `Fulow.Application.Interfaces.Redis` is now `Fulow.Application.Interfaces.Coordination`. `IRedisLockService`, `IRedisSchedulerService`, `IRedisStatsService`, `IRedisWorkerService` and `IRedisCancellationService` became `ILockService`, `ISchedulerStore`, `IStatsStore`, `IWorkerStore` and `ICancellationBus`. Only code built against the API's assemblies is affected.
- The emergency stop, when it is active during the upgrade, has to be set again if `FulowConfig:Redis:Database` is not `0`: it moved from that database to the one the connection string selects.
- `GET` system configuration: `redis` is null when `FulowConfig:Coordination:Type` is `Postgres`, and `rabbitMQ` is null on every transport other than RabbitMQ. New field `coordination`.
- A new database without `FULOW_ROOT_PASSWORD` gets no random root password any more. The API prints a setup token, and the dashboard asks for it once. An empty `FULOW_ROOT_PASSWORD` counts as not set.
