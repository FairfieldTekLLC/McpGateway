using HQ.MCPGateway.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HQ.MCPGateway.Migrations
{
    [DbContext(typeof(GatewayDb))]
    [Migration("20261209000000_RemoveUpstreamOAuth")]
    /// <inheritdoc />
    public partial class RemoveUpstreamOAuth : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "UpstreamOAuthStateNonces");

            migrationBuilder.DropTable(
                name: "UpstreamOAuthTokens");

            migrationBuilder.DropTable(
                name: "UpstreamOAuthClients");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new NotSupportedException("Upstream OAuth tables cannot be restored by this migration.");
        }
    }
}
