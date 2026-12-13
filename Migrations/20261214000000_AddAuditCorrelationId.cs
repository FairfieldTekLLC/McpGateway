using HQ.MCPGateway.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HQ.MCPGateway.Migrations;

/// <inheritdoc />
[DbContext(typeof(GatewayDb))]
[Migration("20261214000000_AddAuditCorrelationId")]
public partial class AddAuditCorrelationId : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "CorrelationId",
            table: "Audits",
            type: "nvarchar(128)",
            maxLength: 128,
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Audits_CorrelationId",
            table: "Audits",
            column: "CorrelationId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Audits_CorrelationId",
            table: "Audits");

        migrationBuilder.DropColumn(
            name: "CorrelationId",
            table: "Audits");
    }
}
