using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Milvaion.Infrastructure.Persistence.Context;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <summary>
/// Tables of the PostgreSQL message transport. Used through plain SQL only, see <see cref="AddPostgresCoordination"/>.
/// </summary>
[DbContext(typeof(MilvaionDbContext))]
[Migration("20261202230100_AddPostgresTransport")]
public class AddPostgresTransport : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE "TransportQueues" (
            "Name" text PRIMARY KEY,
            "DeclaredAt" timestamptz NOT NULL DEFAULT clock_timestamp()
        );

        CREATE TABLE "TransportMessages" (
            "Id" bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            "Queue" text NOT NULL,
            "Body" bytea NOT NULL,
            "Headers" jsonb NOT NULL DEFAULT '{}',
            "MessageId" text NULL,
            "CorrelationId" text NULL,
            "Priority" smallint NOT NULL DEFAULT 0,
            "EnqueuedAt" timestamptz NOT NULL DEFAULT clock_timestamp(),
            "VisibleAt" timestamptz NOT NULL DEFAULT clock_timestamp(),
            "LeaseId" uuid NULL,
            "DeliveryCount" integer NOT NULL DEFAULT 0,
            "DeadLetteredAt" timestamptz NULL
        ) WITH (fillfactor = 70, autovacuum_vacuum_scale_factor = 0.02);

        CREATE INDEX "IX_TransportMessages_Queue_Priority_Id" ON "TransportMessages" ("Queue", "Priority" DESC, "Id");
        """);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""DROP TABLE "TransportMessages", "TransportQueues";""");
}
