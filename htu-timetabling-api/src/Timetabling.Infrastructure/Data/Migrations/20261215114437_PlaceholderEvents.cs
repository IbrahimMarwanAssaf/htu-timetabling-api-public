using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Timetabling.Infrastructure.Data.Migrations
{
    /// <summary>
    /// Bootcamp patterns and placeholder events (HC-027, HC-029, FR-056). Only adds: new columns are false, 0 or empty for
    /// existing rows, one new table and the two Bootcamp day patterns. No existing row changes.
    /// </summary>
    public partial class PlaceholderEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "session_day",
                table: "day_patterns",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "is_bootcamp",
                table: "course_groups",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "is_placeholder",
                table: "course_groups",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "session_slot",
                table: "assignments",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "placeholder_events",
                columns: table => new
                {
                    section_id = table.Column<int>(type: "integer", nullable: false),
                    day_pattern_id = table.Column<int>(type: "integer", nullable: true),
                    start_slot = table.Column<int>(type: "integer", nullable: true),
                    session_slot = table.Column<int>(type: "integer", nullable: true),
                    hall_id = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_placeholder_events", x => x.section_id);
                    table.CheckConstraint("ck_placeholder_event_slots", "start_slot BETWEEN 1 AND 6 AND session_slot BETWEEN 1 AND 6");
                    table.CheckConstraint("ck_placeholder_event_time", "(day_pattern_id IS NULL) = (start_slot IS NULL) AND (session_slot IS NULL OR start_slot IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_placeholder_events_day_patterns_day_pattern_id",
                        column: x => x.day_pattern_id,
                        principalTable: "day_patterns",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_placeholder_events_halls_hall_id",
                        column: x => x.hall_id,
                        principalTable: "halls",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_placeholder_events_sections_section_id",
                        column: x => x.section_id,
                        principalTable: "sections",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "day_patterns",
                columns: new[] { "id", "code", "days", "for_fall_spring", "for_summer", "session_day" },
                values: new object[,]
                {
                    { 7, "SUN/WED+TUE", 18, true, false, 8 },
                    { 8, "MON/THU+SAT", 36, true, false, 1 }
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_course_group_bootcamp",
                table: "course_groups",
                sql: "NOT is_bootcamp OR (is_placeholder AND meeting_slots = 2)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_assignment_session_slot",
                table: "assignments",
                sql: "session_slot BETWEEN 1 AND 6");

            migrationBuilder.CreateIndex(
                name: "ix_placeholder_events_day_pattern_id",
                table: "placeholder_events",
                column: "day_pattern_id");

            migrationBuilder.CreateIndex(
                name: "ix_placeholder_events_hall_id",
                table: "placeholder_events",
                column: "hall_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "placeholder_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_course_group_bootcamp",
                table: "course_groups");

            migrationBuilder.DropCheckConstraint(
                name: "ck_assignment_session_slot",
                table: "assignments");

            migrationBuilder.DeleteData(
                table: "day_patterns",
                keyColumn: "id",
                keyValue: 7);

            migrationBuilder.DeleteData(
                table: "day_patterns",
                keyColumn: "id",
                keyValue: 8);

            migrationBuilder.DropColumn(
                name: "session_day",
                table: "day_patterns");

            migrationBuilder.DropColumn(
                name: "is_bootcamp",
                table: "course_groups");

            migrationBuilder.DropColumn(
                name: "is_placeholder",
                table: "course_groups");

            migrationBuilder.DropColumn(
                name: "session_slot",
                table: "assignments");
        }
    }
}
