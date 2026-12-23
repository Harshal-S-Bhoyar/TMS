using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TMS.Api.Common.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddSingleSuperAdminIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "UX_Users_SingleSuperAdmin",
                table: "Users",
                column: "Role",
                unique: true,
                filter: "[Role] = 'SuperAdmin'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_Users_SingleSuperAdmin",
                table: "Users");
        }
    }
}
