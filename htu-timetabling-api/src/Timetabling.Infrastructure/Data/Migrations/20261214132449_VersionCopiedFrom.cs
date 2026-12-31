using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Timetabling.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class VersionCopiedFrom : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "copied_from_version_id",
                table: "timetable_versions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_timetable_versions_copied_from_version_id",
                table: "timetable_versions",
                column: "copied_from_version_id");

            migrationBuilder.AddForeignKey(
                name: "fk_timetable_versions_timetable_versions_copied_from_version_id",
                table: "timetable_versions",
                column: "copied_from_version_id",
                principalTable: "timetable_versions",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_timetable_versions_timetable_versions_copied_from_version_id",
                table: "timetable_versions");

            migrationBuilder.DropIndex(
                name: "ix_timetable_versions_copied_from_version_id",
                table: "timetable_versions");

            migrationBuilder.DropColumn(
                name: "copied_from_version_id",
                table: "timetable_versions");
        }
    }
}
