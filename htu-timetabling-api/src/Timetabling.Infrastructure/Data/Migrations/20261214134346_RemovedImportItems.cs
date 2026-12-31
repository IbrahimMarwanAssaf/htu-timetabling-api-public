using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Timetabling.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class RemovedImportItems : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "removed_import_items",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    kind = table.Column<int>(type: "integer", nullable: false),
                    course_group_id = table.Column<int>(type: "integer", nullable: false),
                    code = table.Column<string>(type: "text", nullable: true),
                    hall_id = table.Column<int>(type: "integer", nullable: true),
                    instructor_id = table.Column<int>(type: "integer", nullable: true),
                    term_id = table.Column<int>(type: "integer", nullable: true),
                    removed_by = table.Column<string>(type: "text", nullable: true),
                    removed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_removed_import_items", x => x.id);
                    table.ForeignKey(
                        name: "fk_removed_import_items_course_groups_course_group_id",
                        column: x => x.course_group_id,
                        principalTable: "course_groups",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_removed_import_items_course_group_id",
                table: "removed_import_items",
                column: "course_group_id");

            migrationBuilder.CreateIndex(
                name: "ix_removed_import_items_kind_course_group_id_code_hall_id_inst",
                table: "removed_import_items",
                columns: new[] { "kind", "course_group_id", "code", "hall_id", "instructor_id", "term_id" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "removed_import_items");
        }
    }
}
