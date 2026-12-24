using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EShop.Identity.Infrastructure.Data.Migrations
{
    /// <summary>
    /// <c>role_claims</c> starts to hold the permissions of roles, one row each, and a role cannot hold the same one twice.
    /// </summary>
    /// <remarks>
    /// Nothing in the application has written to this table before, so it is expected to be empty. The delete is for a
    /// database somebody has edited by hand: with a repeated row in it the index could not be created, and Identity runs
    /// its migrations at startup, so the service would not start. It keeps the first of the identical rows.
    /// <para>
    /// The new index starts with <c>RoleId</c>, so it also does the work of the one it replaces.
    /// </para>
    /// </remarks>
    public partial class UniqueRoleClaims : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DELETE FROM role_claims AS repeated
                USING role_claims AS first
                WHERE repeated."RoleId" = first."RoleId"
                  AND repeated."ClaimType" = first."ClaimType"
                  AND repeated."ClaimValue" = first."ClaimValue"
                  AND repeated."Id" > first."Id";
                """);

            migrationBuilder.DropIndex(
                name: "IX_role_claims_RoleId",
                table: "role_claims");

            migrationBuilder.CreateIndex(
                name: "IX_role_claims_RoleId_ClaimType_ClaimValue",
                table: "role_claims",
                columns: new[] { "RoleId", "ClaimType", "ClaimValue" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_role_claims_RoleId_ClaimType_ClaimValue",
                table: "role_claims");

            migrationBuilder.CreateIndex(
                name: "IX_role_claims_RoleId",
                table: "role_claims",
                column: "RoleId");
        }
    }
}
