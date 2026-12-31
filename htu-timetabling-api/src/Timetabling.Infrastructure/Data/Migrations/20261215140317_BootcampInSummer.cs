using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Timetabling.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class BootcampInSummer : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateData(
                table: "day_patterns",
                keyColumn: "id",
                keyValue: 7,
                column: "for_summer",
                value: true);

            migrationBuilder.UpdateData(
                table: "day_patterns",
                keyColumn: "id",
                keyValue: 8,
                column: "for_summer",
                value: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateData(
                table: "day_patterns",
                keyColumn: "id",
                keyValue: 7,
                column: "for_summer",
                value: false);

            migrationBuilder.UpdateData(
                table: "day_patterns",
                keyColumn: "id",
                keyValue: 8,
                column: "for_summer",
                value: false);
        }
    }
}
