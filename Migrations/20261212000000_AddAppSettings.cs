using HQ.MCPGateway.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HQ.MCPGateway.Migrations;

/// <inheritdoc />
[DbContext(typeof(GatewayDb))]
[Migration("20261212000000_AddAppSettings")]
public partial class AddAppSettings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Idempotent: the runtime loader/saver also creates this table if it is missing.
        migrationBuilder.Sql(HQ.MCPGateway.Configuration.DatabaseSettings.CreateTableSql);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AppSettings");
    }
}
