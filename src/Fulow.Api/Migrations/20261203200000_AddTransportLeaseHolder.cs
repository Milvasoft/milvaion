using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Fulow.Infrastructure.Persistence.Context;

#nullable disable

namespace Fulow.Api.Migrations;

/// <summary>
/// Records which worker instance holds the lease of a transport message, so the worker gateway can refuse status updates
/// of an instance whose lease another instance took over. Used through plain SQL only, see <see cref="AddPostgresTransport"/>.
/// </summary>
[DbContext(typeof(FulowDbContext))]
[Migration("20261203200000_AddTransportLeaseHolder")]
public class AddTransportLeaseHolder : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE "TransportMessages" ADD COLUMN IF NOT EXISTS "LeasedBy" text NULL;
        """);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""ALTER TABLE "TransportMessages" DROP COLUMN IF EXISTS "LeasedBy";""");
}
