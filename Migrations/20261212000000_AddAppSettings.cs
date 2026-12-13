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
        migrationBuilder.CreateTable(
            name: "AppSettings",
            columns: table => new
            {
                Key = table.Column<string>(maxLength: 450, nullable: false),
                Value = table.Column<string>(nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_AppSettings", x => x.Key));
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AppSettings");
    }
}
