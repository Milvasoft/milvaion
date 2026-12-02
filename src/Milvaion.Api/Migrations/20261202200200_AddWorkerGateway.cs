using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Milvaion.Infrastructure.Persistence.Context;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <summary>
/// Workers registered through the HTTP gateway, per API key. Used through plain SQL only, see <see cref="AddPostgresCoordination"/>.
/// </summary>
[DbContext(typeof(MilvaionDbContext))]
[Migration("20261202200200_AddWorkerGateway")]
public class AddWorkerGateway : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE "WorkerGatewayRegistrations" (
            "WorkerId" text NOT NULL,
            "ApiKeyId" integer NOT NULL,
            "ProjectId" integer NOT NULL,
            "RegisteredAt" timestamptz NOT NULL DEFAULT clock_timestamp(),
            PRIMARY KEY ("WorkerId", "ApiKeyId")
        );
        """);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""DROP TABLE "WorkerGatewayRegistrations";""");
}
