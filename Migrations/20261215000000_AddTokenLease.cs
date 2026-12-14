using HQ.MCPGateway.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HQ.MCPGateway.Migrations;

/// <inheritdoc />
[DbContext(typeof(GatewayDb))]
[Migration("20261215000000_AddTokenLease")]
public partial class AddTokenLease : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "TokenLeases",
            columns: table => new
            {
                Key = table.Column<string>(maxLength: 450, nullable: false),
                OwnerId = table.Column<string>(maxLength: 64, nullable: false),
                ExpiresAt = table.Column<DateTimeOffset>(nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_TokenLeases", x => x.Key));
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "TokenLeases");
    }
}
