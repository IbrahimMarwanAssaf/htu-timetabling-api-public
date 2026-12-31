using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Timetabling.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class RunBaseVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "base_version_id",
                table: "runs",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_runs_base_version_id",
                table: "runs",
                column: "base_version_id");

            migrationBuilder.AddForeignKey(
                name: "fk_runs_timetable_versions_base_version_id",
                table: "runs",
                column: "base_version_id",
                principalTable: "timetable_versions",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_runs_timetable_versions_base_version_id",
                table: "runs");

            migrationBuilder.DropIndex(
                name: "ix_runs_base_version_id",
                table: "runs");

            migrationBuilder.DropColumn(
                name: "base_version_id",
                table: "runs");
        }
    }
}
