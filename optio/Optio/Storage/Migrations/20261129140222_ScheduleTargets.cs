using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Optio.Storage.Migrations
{
    /// <inheritdoc />
    public partial class ScheduleTargets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "targets",
                table: "schedules",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'[]'::jsonb"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "targets", table: "schedules");
        }
    }
}
