using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Timetabling.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class HallBuildingAndSectionActive : Migration
    {
        /// <summary>D-83: halls get an optional building (null for the existing halls); every existing section stays active.</summary>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "is_active",
                table: "sections",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "building",
                table: "halls",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "is_active",
                table: "sections");

            migrationBuilder.DropColumn(
                name: "building",
                table: "halls");
        }
    }
}
