using HQ.MCPGateway.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HQ.MCPGateway.Migrations
{
    [DbContext(typeof(GatewayDb))]
    [Migration("20261208000000_AddAuditIdempotencyKey")]
    /// <inheritdoc />
    public partial class AddAuditIdempotencyKey : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "IdempotencyKey",
                table: "Audits",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResultJson",
                table: "Audits",
                type: "nvarchar(max)",
                nullable: true);

            // Indexed principal identifiers must be bounded; SQL Server cannot index nvarchar(max).
            migrationBuilder.AlterColumn<string>(
                name: "PrincipalObjectId",
                table: "Audits",
                type: "nvarchar(450)",
                maxLength: 450,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");

            migrationBuilder.CreateIndex(
                name: "IX_Audits_PrincipalObjectId_ToolId_IdempotencyKey",
                table: "Audits",
                columns: new[] { "PrincipalObjectId", "ToolId", "IdempotencyKey" },
                unique: true,
                filter: "[IdempotencyKey] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Audits_PrincipalObjectId_ToolId_IdempotencyKey",
                table: "Audits");

            migrationBuilder.AlterColumn<string>(
                name: "PrincipalObjectId",
                table: "Audits",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(450)",
                oldMaxLength: 450);

            migrationBuilder.DropColumn(
                name: "IdempotencyKey",
                table: "Audits");

            migrationBuilder.DropColumn(
                name: "ResultJson",
                table: "Audits");
        }
    }
}
