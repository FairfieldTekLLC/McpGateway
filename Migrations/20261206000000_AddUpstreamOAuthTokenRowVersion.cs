using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HQ.MCPGateway.Migrations
{
    /// <inheritdoc />
    public partial class AddUpstreamOAuthTokenRowVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // SQL Server fills a rowversion column automatically, including for existing rows.
            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "UpstreamOAuthTokens",
                type: "rowversion",
                rowVersion: true,
                nullable: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "UpstreamOAuthTokens");
        }
    }
}
