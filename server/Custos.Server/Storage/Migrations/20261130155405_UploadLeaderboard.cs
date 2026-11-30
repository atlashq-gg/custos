using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Custos.Server.Storage.Migrations
{
    /// <inheritdoc />
    public partial class UploadLeaderboard : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "stockpiles_refreshed",
                table: "uploads",
                type: "integer",
                nullable: false,
                defaultValue: 0
            );

            migrationBuilder.CreateTable(
                name: "uploader_points",
                columns: table => new
                {
                    guild_id = table.Column<long>(type: "bigint", nullable: false),
                    discord_user_id = table.Column<long>(type: "bigint", nullable: false),
                    points = table.Column<long>(type: "bigint", nullable: false),
                    last_upload_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_uploader_points", x => new
                    {
                        x.guild_id,
                        x.discord_user_id,
                    });
                }
            );

            migrationBuilder.CreateIndex(
                name: "ix_uploads_guild_id_war_id_received_at",
                table: "uploads",
                columns: new[] { "guild_id", "war_id", "received_at" }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "uploader_points");

            migrationBuilder.DropIndex(
                name: "ix_uploads_guild_id_war_id_received_at",
                table: "uploads"
            );

            migrationBuilder.DropColumn(name: "stockpiles_refreshed", table: "uploads");
        }
    }
}
