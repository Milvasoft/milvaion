using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Fulow.Infrastructure.Persistence.Context;

#nullable disable

namespace Fulow.Api.Migrations;

/// <summary>
/// Workers registered through the HTTP gateway, per API key. Used through plain SQL only, see <see cref="AddPostgresCoordination"/>.
/// </summary>
[DbContext(typeof(FulowDbContext))]
[Migration("20261203010200_AddWorkerGateway")]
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
