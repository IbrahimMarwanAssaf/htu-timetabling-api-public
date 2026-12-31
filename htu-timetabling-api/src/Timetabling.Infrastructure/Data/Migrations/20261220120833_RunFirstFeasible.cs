using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Timetabling.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class RunFirstFeasible : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "first_feasible_seconds",
                table: "runs",
                type: "double precision",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "first_feasible_seconds",
                table: "runs");
        }
    }
}
