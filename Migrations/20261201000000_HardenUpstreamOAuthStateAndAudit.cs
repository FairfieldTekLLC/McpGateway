using System;
using HQ.MCPGateway.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HQ.MCPGateway.Migrations;

[DbContext(typeof(GatewayDb))]
[Migration("20261201000000_HardenUpstreamOAuthStateAndAudit")]
public sealed class HardenUpstreamOAuthStateAndAudit : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ContextJson",
            table: "Audits",
            type: "nvarchar(max)",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ErrorType",
            table: "Audits",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "EventCode",
            table: "Audits",
            type: "nvarchar(120)",
            maxLength: 120,
            nullable: true);

        migrationBuilder.AlterColumn<string>(
            name: "ErrorCode",
            table: "Audits",
            type: "nvarchar(120)",
            maxLength: 120,
            nullable: true,
            oldClrType: typeof(string),
            oldType: "nvarchar(max)",
            oldNullable: true);

        migrationBuilder.CreateTable(
            name: "UpstreamOAuthStateNonces",
            columns: table => new
            {
                Nonce = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                Subject = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                McpServerId = table.Column<int>(type: "int", nullable: false),
                ExpiresUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_UpstreamOAuthStateNonces", x => x.Nonce);
                table.ForeignKey(
                    name: "FK_UpstreamOAuthStateNonces_Servers_McpServerId",
                    column: x => x.McpServerId,
                    principalTable: "Servers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Audits_OccurredAt",
            table: "Audits",
            column: "OccurredAt");

        migrationBuilder.CreateIndex(
            name: "IX_UpstreamOAuthStateNonces_ExpiresUtc",
            table: "UpstreamOAuthStateNonces",
            column: "ExpiresUtc");

        migrationBuilder.CreateIndex(
            name: "IX_UpstreamOAuthStateNonces_McpServerId",
            table: "UpstreamOAuthStateNonces",
            column: "McpServerId");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "UpstreamOAuthStateNonces");

        migrationBuilder.DropIndex(
            name: "IX_Audits_OccurredAt",
            table: "Audits");

        migrationBuilder.DropColumn(
            name: "ContextJson",
            table: "Audits");

        migrationBuilder.DropColumn(
            name: "ErrorType",
            table: "Audits");

        migrationBuilder.DropColumn(
            name: "EventCode",
            table: "Audits");

        migrationBuilder.AlterColumn<string>(
            name: "ErrorCode",
            table: "Audits",
            type: "nvarchar(max)",
            nullable: true,
            oldClrType: typeof(string),
            oldType: "nvarchar(120)",
            oldMaxLength: 120,
            oldNullable: true);
    }
}
