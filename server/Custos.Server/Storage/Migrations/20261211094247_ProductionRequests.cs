using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Custos.Server.Storage.Migrations
{
    /// <inheritdoc />
    public partial class ProductionRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "production_requests",
                columns: table => new
                {
                    guild_id = table.Column<long>(type: "bigint", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    war_id = table.Column<Guid>(type: "uuid", nullable: false),
                    category = table.Column<string>(type: "text", nullable: false),
                    code_name = table.Column<string>(type: "text", nullable: false),
                    queues = table.Column<int>(type: "integer", nullable: true),
                    indefinite = table.Column<bool>(type: "boolean", nullable: false),
                    done = table.Column<int>(type: "integer", nullable: false),
                    rank = table.Column<int>(type: "integer", nullable: true),
                    state = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    created_by = table.Column<long>(type: "bigint", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    updated_by = table.Column<long>(type: "bigint", nullable: false),
                    closed_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    closed_by = table.Column<long>(type: "bigint", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_production_requests", x => new
                    {
                        x.guild_id,
                        x.request_id,
                    });
                    table.ForeignKey(
                        name: "fk_production_requests_wars_war_id",
                        column: x => x.war_id,
                        principalTable: "wars",
                        principalColumn: "war_id"
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "production_request_batches",
                columns: table => new
                {
                    guild_id = table.Column<long>(type: "bigint", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    structure_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<string>(type: "text", nullable: false),
                    started_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    discord_user_id = table.Column<long>(type: "bigint", nullable: true),
                    crates = table.Column<short>(type: "smallint", nullable: false),
                    upload_id = table.Column<Guid>(type: "uuid", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_production_request_batches", x => new
                    {
                        x.guild_id,
                        x.request_id,
                        x.structure_id,
                        x.user_id,
                        x.started_at,
                    });
                    table.ForeignKey(
                        name: "fk_production_request_batches_production_requests",
                        columns: x => new { x.guild_id, x.request_id },
                        principalTable: "production_requests",
                        principalColumns: new[] { "guild_id", "request_id" },
                        onDelete: ReferentialAction.Cascade
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "ix_production_requests_guild_id_war_id_code_name",
                table: "production_requests",
                columns: new[] { "guild_id", "war_id", "code_name" },
                unique: true,
                filter: "state = 'open'"
            );

            migrationBuilder.CreateIndex(
                name: "ix_production_requests_war_id",
                table: "production_requests",
                column: "war_id"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "production_request_batches");

            migrationBuilder.DropTable(name: "production_requests");
        }
    }
}
