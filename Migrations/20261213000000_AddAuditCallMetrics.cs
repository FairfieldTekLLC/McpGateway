using HQ.MCPGateway.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HQ.MCPGateway.Migrations;

/// <inheritdoc />
[DbContext(typeof(GatewayDb))]
[Migration("20261213000000_AddAuditCallMetrics")]
public partial class AddAuditCallMetrics : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(
            name: "DurationMs",
            table: "Audits",
            type: "bigint",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "RequestBytes",
            table: "Audits",
            type: "bigint",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "ResponseBytes",
            table: "Audits",
            type: "bigint",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "UpstreamResponded",
            table: "Audits",
            type: "bit",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "DurationMs",
            table: "Audits");

        migrationBuilder.DropColumn(
            name: "RequestBytes",
            table: "Audits");

        migrationBuilder.DropColumn(
            name: "ResponseBytes",
            table: "Audits");

        migrationBuilder.DropColumn(
            name: "UpstreamResponded",
            table: "Audits");
    }
}
