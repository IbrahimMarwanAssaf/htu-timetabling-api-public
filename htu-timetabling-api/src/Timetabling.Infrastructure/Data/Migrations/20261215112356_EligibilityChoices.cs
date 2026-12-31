using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Timetabling.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class EligibilityChoices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "eligibility_choices",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    instructor_id = table.Column<int>(type: "integer", nullable: false),
                    course_group_id = table.Column<int>(type: "integer", nullable: false),
                    term_id = table.Column<int>(type: "integer", nullable: false),
                    allowed = table.Column<bool>(type: "boolean", nullable: false),
                    made_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    made_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_eligibility_choices", x => x.id);
                    table.ForeignKey(
                        name: "fk_eligibility_choices_course_groups_course_group_id",
                        column: x => x.course_group_id,
                        principalTable: "course_groups",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_eligibility_choices_instructors_instructor_id",
                        column: x => x.instructor_id,
                        principalTable: "instructors",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_eligibility_choices_terms_term_id",
                        column: x => x.term_id,
                        principalTable: "terms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_eligibility_choices_course_group_id",
                table: "eligibility_choices",
                column: "course_group_id");

            migrationBuilder.CreateIndex(
                name: "ix_eligibility_choices_instructor_id_course_group_id_made_at",
                table: "eligibility_choices",
                columns: new[] { "instructor_id", "course_group_id", "made_at" });

            migrationBuilder.CreateIndex(
                name: "ix_eligibility_choices_term_id",
                table: "eligibility_choices",
                column: "term_id");

            // D-61: removals recorded before this table existed are choices too; they keep their own time. Copies in
            // pre-filled terms (carried_from_term_id) are left out. Only the new table is written.
            migrationBuilder.Sql("""
                INSERT INTO eligibility_choices (instructor_id, course_group_id, term_id, allowed, made_by, made_at)
                SELECT r.instructor_id, r.course_group_id, r.term_id, false, left(r.removed_by, 256), r.removed_at
                FROM removed_import_items r
                JOIN instructors i ON i.id = r.instructor_id
                JOIN terms t ON t.id = r.term_id
                WHERE r.kind = 3 AND r.carried_from_term_id IS NULL
                ORDER BY r.removed_at, r.id;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "eligibility_choices");
        }
    }
}
