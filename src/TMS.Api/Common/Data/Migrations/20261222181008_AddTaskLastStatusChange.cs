using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TMS.Api.Common.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddTaskLastStatusChange : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastStatusChangedAt",
                table: "Tasks",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "LastStatusChangedById",
                table: "Tasks",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastStatusChangedFrom",
                table: "Tasks",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Tasks_LastStatusChangedById",
                table: "Tasks",
                column: "LastStatusChangedById",
                filter: "[LastStatusChangedById] IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_Tasks_Users_LastStatusChangedById",
                table: "Tasks",
                column: "LastStatusChangedById",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Tasks_Users_LastStatusChangedById",
                table: "Tasks");

            migrationBuilder.DropIndex(
                name: "IX_Tasks_LastStatusChangedById",
                table: "Tasks");

            migrationBuilder.DropColumn(
                name: "LastStatusChangedAt",
                table: "Tasks");

            migrationBuilder.DropColumn(
                name: "LastStatusChangedById",
                table: "Tasks");

            migrationBuilder.DropColumn(
                name: "LastStatusChangedFrom",
                table: "Tasks");
        }
    }
}
