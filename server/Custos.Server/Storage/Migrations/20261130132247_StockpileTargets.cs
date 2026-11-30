using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Custos.Server.Storage.Migrations
{
    /// <inheritdoc />
    public partial class StockpileTargets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "stockpile_targets",
                columns: table => new
                {
                    guild_id = table.Column<long>(type: "bigint", nullable: false),
                    war_id = table.Column<Guid>(type: "uuid", nullable: false),
                    stockpile_id = table.Column<Guid>(type: "uuid", nullable: false),
                    entries = table.Column<string>(type: "jsonb", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    updated_by = table.Column<long>(type: "bigint", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stockpile_targets", x => new
                    {
                        x.guild_id,
                        x.war_id,
                        x.stockpile_id,
                    });
                    table.ForeignKey(
                        name: "fk_stockpile_targets_wars_war_id",
                        column: x => x.war_id,
                        principalTable: "wars",
                        principalColumn: "war_id"
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "target_template_changes",
                columns: table => new
                {
                    guild_id = table.Column<long>(type: "bigint", nullable: false),
                    template_id = table.Column<Guid>(type: "uuid", nullable: false),
                    change_id = table.Column<Guid>(type: "uuid", nullable: false),
                    changed_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    user_id = table.Column<long>(type: "bigint", nullable: false),
                    origin = table.Column<string>(type: "text", nullable: false),
                    action = table.Column<string>(type: "text", nullable: false),
                    mode = table.Column<string>(type: "text", nullable: true),
                    source_template_id = table.Column<Guid>(type: "uuid", nullable: true),
                    source_stockpile_id = table.Column<Guid>(type: "uuid", nullable: true),
                    name = table.Column<string>(type: "text", nullable: false),
                    entries = table.Column<string>(type: "jsonb", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_target_template_changes", x => new
                    {
                        x.guild_id,
                        x.template_id,
                        x.change_id,
                    });
                }
            );

            migrationBuilder.CreateTable(
                name: "target_templates",
                columns: table => new
                {
                    guild_id = table.Column<long>(type: "bigint", nullable: false),
                    template_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    entries = table.Column<string>(type: "jsonb", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    updated_by = table.Column<long>(type: "bigint", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_target_templates", x => new { x.guild_id, x.template_id });
                }
            );

            migrationBuilder.CreateIndex(
                name: "ix_stockpile_targets_war_id",
                table: "stockpile_targets",
                column: "war_id"
            );

            // EF Core cannot declare an index on an expression. A template name is unique in one
            // guild, without regard to case.
            migrationBuilder.Sql(
                "CREATE UNIQUE INDEX ix_target_templates_name ON target_templates "
                    + "(guild_id, lower(name))"
            );

            // EF Core cannot declare a partitioned table. The server creates the partition of a
            // new war (WarRegistry), so the migration creates the partitions of the existing wars.
            migrationBuilder.Sql(
                """
                CREATE TABLE stockpile_target_changes (
                    guild_id      bigint      NOT NULL,
                    war_id        uuid        NOT NULL,
                    stockpile_id  uuid        NOT NULL,
                    change_id     uuid        NOT NULL,
                    changed_at    timestamptz NOT NULL,
                    user_id       bigint      NOT NULL,
                    origin        text        NOT NULL,
                    action        text        NOT NULL,
                    mode          text        NOT NULL,
                    template_id   uuid,
                    template_name text,
                    entries       jsonb       NOT NULL,
                    CONSTRAINT pk_stockpile_target_changes
                        PRIMARY KEY (guild_id, war_id, stockpile_id, change_id)
                ) PARTITION BY LIST (war_id);

                DO $$
                DECLARE war record;
                BEGIN
                    FOR war IN SELECT war_id, war_number FROM wars LOOP
                        EXECUTE format(
                            'CREATE TABLE IF NOT EXISTS stockpile_target_changes_w%s '
                                || 'PARTITION OF stockpile_target_changes FOR VALUES IN (%L)',
                            war.war_number,
                            war.war_id
                        );
                    END LOOP;
                END
                $$;
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "stockpile_target_changes");

            migrationBuilder.DropTable(name: "stockpile_targets");

            migrationBuilder.DropTable(name: "target_template_changes");

            migrationBuilder.DropTable(name: "target_templates");
        }
    }
}
