using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HQ.MCPGateway.Migrations
{
    /// <inheritdoc />
    public partial class AddUpstreamOAuth : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "UpstreamOAuthClients",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    McpServerId = table.Column<int>(type: "int", nullable: false),
                    Issuer = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: false),
                    ClientId = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    AuthorizationEndpoint = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: false),
                    TokenEndpoint = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: false),
                    RedirectUri = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: false),
                    RegisteredAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UpstreamOAuthClients", x => x.Id);
                    table.ForeignKey(
                        name: "FK_UpstreamOAuthClients_Servers_McpServerId",
                        column: x => x.McpServerId,
                        principalTable: "Servers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "UpstreamOAuthTokens",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    McpServerId = table.Column<int>(type: "int", nullable: false),
                    PrincipalObjectId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    TenantId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    EncryptedAccessToken = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    EncryptedRefreshToken = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Scope = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UpstreamOAuthTokens", x => x.Id);
                    table.ForeignKey(
                        name: "FK_UpstreamOAuthTokens_Servers_McpServerId",
                        column: x => x.McpServerId,
                        principalTable: "Servers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_UpstreamOAuthClients_McpServerId",
                table: "UpstreamOAuthClients",
                column: "McpServerId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UpstreamOAuthTokens_McpServerId_TenantId_PrincipalObjectId",
                table: "UpstreamOAuthTokens",
                columns: new[] { "McpServerId", "TenantId", "PrincipalObjectId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "UpstreamOAuthClients");

            migrationBuilder.DropTable(
                name: "UpstreamOAuthTokens");
        }
    }
}
