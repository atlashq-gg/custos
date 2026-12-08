using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Custos.Server.Storage.Migrations
{
    /// <summary>The all-time points of each board: uploads, and production in total and for each
    /// category (issue #289). The points before are the points of the upload board.</summary>
    public partial class LeaderboardBoards : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(name: "pk_member_points", table: "member_points");

            migrationBuilder.AddColumn<string>(
                name: "board",
                table: "member_points",
                type: "text",
                nullable: false,
                defaultValue: "uploads"
            );

            // The server always names the board; the default is only for the rows before.
            migrationBuilder.Sql("ALTER TABLE member_points ALTER COLUMN board DROP DEFAULT;");

            migrationBuilder.AddPrimaryKey(
                name: "pk_member_points",
                table: "member_points",
                columns: new[] { "guild_id", "discord_user_id", "board" }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM member_points WHERE board <> 'uploads';");

            migrationBuilder.DropPrimaryKey(name: "pk_member_points", table: "member_points");

            migrationBuilder.DropColumn(name: "board", table: "member_points");

            migrationBuilder.AddPrimaryKey(
                name: "pk_member_points",
                table: "member_points",
                columns: new[] { "guild_id", "discord_user_id" }
            );
        }
    }
}
