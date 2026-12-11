using HQ.MCPGateway.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HQ.MCPGateway.Migrations
{
    [DbContext(typeof(GatewayDb))]
    [Migration("20261210000000_AddEntraTokenCache")]
    /// <inheritdoc />
    public partial class AddEntraTokenCache : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Schema required by Microsoft.Extensions.Caching.SqlServer (AddDistributedSqlServerCache),
            // which MSAL uses to persist delegated token/account data for AddDistributedTokenCaches().
            // Without this table, silent token acquisition fails with MsalUiRequiredException.
            migrationBuilder.Sql(@"
IF OBJECT_ID(N'dbo.EntraTokenCache', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[EntraTokenCache] (
        [Id] nvarchar(449) NOT NULL,
        [Value] varbinary(max) NOT NULL,
        [ExpiresAtTime] datetimeoffset NOT NULL,
        [SlidingExpirationInSeconds] bigint NULL,
        [AbsoluteExpiration] datetimeoffset NULL,
        CONSTRAINT [pk_EntraTokenCache_Id] PRIMARY KEY CLUSTERED ([Id] ASC)
    );

    CREATE NONCLUSTERED INDEX [Index_ExpiresAtTime]
        ON [dbo].[EntraTokenCache] ([ExpiresAtTime]);
END;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "IF OBJECT_ID(N'dbo.EntraTokenCache', N'U') IS NOT NULL DROP TABLE [dbo].[EntraTokenCache];");
        }
    }
}
