using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Timetabling.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class EditableSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_assignments_day_patterns_day_pattern_id",
                table: "assignments");

            migrationBuilder.AddColumn<bool>(
                name: "is_manual",
                table: "clash_groups",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // FR-016: a group whose name is not that of a generated one was never rebuilt by the import; it stays that way.
            migrationBuilder.Sql("UPDATE clash_groups SET is_manual = true WHERE name !~ '^(2022|2026)-(CS|CYS|DSAI)-Y[0-9]+$';");

            migrationBuilder.CreateTable(
                name: "programs",
                columns: table => new
                {
                    program = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_programs", x => x.program);
                });

            migrationBuilder.CreateTable(
                name: "section_limits",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false),
                    pearson = table.Column<int>(type: "integer", nullable: false),
                    other = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_section_limits", x => x.id);
                    table.CheckConstraint("ck_section_limits_one_row", "id = 1 AND pearson > 0 AND other > 0");
                });

            migrationBuilder.InsertData(
                table: "programs",
                columns: new[] { "program", "name" },
                values: new object[,]
                {
                    { 1, "Computer Science" },
                    { 2, "Cybersecurity" },
                    { 3, "Data Science and Artificial Intelligence" }
                });

            migrationBuilder.InsertData(
                table: "section_limits",
                columns: new[] { "id", "other", "pearson" },
                values: new object[] { 1, 24, 22 });

            migrationBuilder.AddForeignKey(
                name: "fk_assignments_day_patterns_day_pattern_id",
                table: "assignments",
                column: "day_pattern_id",
                principalTable: "day_patterns",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_assignments_day_patterns_day_pattern_id",
                table: "assignments");

            migrationBuilder.DropTable(
                name: "programs");

            migrationBuilder.DropTable(
                name: "section_limits");

            migrationBuilder.DropColumn(
                name: "is_manual",
                table: "clash_groups");

            migrationBuilder.AddForeignKey(
                name: "fk_assignments_day_patterns_day_pattern_id",
                table: "assignments",
                column: "day_pattern_id",
                principalTable: "day_patterns",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
