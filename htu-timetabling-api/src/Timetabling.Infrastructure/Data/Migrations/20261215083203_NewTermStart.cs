using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Timetabling.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class NewTermStart : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "carried_from_term_id",
                table: "removed_import_items",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ticked_in_form",
                table: "removed_import_items",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AlterColumn<bool>(
                name: "available_in_summer",
                table: "instructors",
                type: "boolean",
                nullable: false,
                defaultValue: false,
                oldClrType: typeof(bool),
                oldType: "boolean");

            migrationBuilder.AddColumn<int>(
                name: "summer_availability_source",
                table: "instructors",
                type: "integer",
                nullable: true);

            // D-56, D-52: until now every instructor started as available, so "not available" can only have been set on
            // the screen. Mark it as such, or the next import would overwrite it. Only the new column is written.
            migrationBuilder.Sql("UPDATE instructors SET summer_availability_source = 2 WHERE NOT available_in_summer;");

            migrationBuilder.AddColumn<int>(
                name: "carried_from_term_id",
                table: "instructor_preferences",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "carried_from_term_id",
                table: "eligibilities",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_instructor_preferences_carried_from_term_id",
                table: "instructor_preferences",
                column: "carried_from_term_id");

            migrationBuilder.CreateIndex(
                name: "ix_eligibilities_carried_from_term_id",
                table: "eligibilities",
                column: "carried_from_term_id");

            migrationBuilder.AddForeignKey(
                name: "fk_eligibilities_terms_carried_from_term_id",
                table: "eligibilities",
                column: "carried_from_term_id",
                principalTable: "terms",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_instructor_preferences_terms_carried_from_term_id",
                table: "instructor_preferences",
                column: "carried_from_term_id",
                principalTable: "terms",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_eligibilities_terms_carried_from_term_id",
                table: "eligibilities");

            migrationBuilder.DropForeignKey(
                name: "fk_instructor_preferences_terms_carried_from_term_id",
                table: "instructor_preferences");

            migrationBuilder.DropIndex(
                name: "ix_instructor_preferences_carried_from_term_id",
                table: "instructor_preferences");

            migrationBuilder.DropIndex(
                name: "ix_eligibilities_carried_from_term_id",
                table: "eligibilities");

            migrationBuilder.DropColumn(
                name: "carried_from_term_id",
                table: "removed_import_items");

            migrationBuilder.DropColumn(
                name: "ticked_in_form",
                table: "removed_import_items");

            migrationBuilder.DropColumn(
                name: "summer_availability_source",
                table: "instructors");

            migrationBuilder.DropColumn(
                name: "carried_from_term_id",
                table: "instructor_preferences");

            migrationBuilder.DropColumn(
                name: "carried_from_term_id",
                table: "eligibilities");

            migrationBuilder.AlterColumn<bool>(
                name: "available_in_summer",
                table: "instructors",
                type: "boolean",
                nullable: false,
                oldClrType: typeof(bool),
                oldType: "boolean",
                oldDefaultValue: false);
        }
    }
}
