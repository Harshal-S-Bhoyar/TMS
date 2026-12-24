using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TMS.Api.Common.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddTeamSoftDeleteFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_Teams_AdminId_Name",
                table: "Teams");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DeletedAt",
                table: "Teams",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "DeletedById",
                table: "Teams",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Teams_DeletedById",
                table: "Teams",
                column: "DeletedById");

            migrationBuilder.CreateIndex(
                name: "UX_Teams_AdminId_Name",
                table: "Teams",
                columns: new[] { "AdminId", "Name" },
                unique: true,
                filter: "[DeletedAt] IS NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_Teams_Users_DeletedById",
                table: "Teams",
                column: "DeletedById",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Teams_Users_DeletedById",
                table: "Teams");

            migrationBuilder.DropIndex(
                name: "IX_Teams_DeletedById",
                table: "Teams");

            migrationBuilder.DropIndex(
                name: "UX_Teams_AdminId_Name",
                table: "Teams");

            migrationBuilder.DropColumn(
                name: "DeletedAt",
                table: "Teams");

            migrationBuilder.DropColumn(
                name: "DeletedById",
                table: "Teams");

            migrationBuilder.CreateIndex(
                name: "UX_Teams_AdminId_Name",
                table: "Teams",
                columns: new[] { "AdminId", "Name" },
                unique: true);
        }
    }
}
