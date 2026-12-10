using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HQ.MCPGateway.Migrations
{
    /// <inheritdoc />
    public partial class AddOAuthConsentGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OAuthConsentGrants",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Subject = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ClientId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Scope = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    GrantedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OAuthConsentGrants", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_OAuthConsentGrants_Subject_ClientId_Scope",
                table: "OAuthConsentGrants",
                columns: new[] { "Subject", "ClientId", "Scope" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OAuthConsentGrants");
        }
    }
}
