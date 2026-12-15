using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HQ.MCPGateway.Migrations
{
    /// <inheritdoc />
    public partial class AddGrantAudits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "GrantAudits",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    OccurredAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ActorSubject = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    ActorName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    TargetPrincipalObjectId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    McpToolId = table.Column<int>(type: "int", nullable: false),
                    ToolName = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false),
                    PreviousAllowed = table.Column<bool>(type: "bit", nullable: true),
                    NewAllowed = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GrantAudits", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_GrantAudits_ActorSubject",
                table: "GrantAudits",
                column: "ActorSubject");

            migrationBuilder.CreateIndex(
                name: "IX_GrantAudits_TargetPrincipalObjectId",
                table: "GrantAudits",
                column: "TargetPrincipalObjectId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "GrantAudits");
        }
    }
}
