using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Custos.Server.Storage.Migrations
{
    /// <inheritdoc />
    public partial class RefineryQueues : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "refinery_queues",
                columns: table => new
                {
                    guild_id = table.Column<long>(type: "bigint", nullable: false),
                    war_id = table.Column<Guid>(type: "uuid", nullable: false),
                    structure_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<string>(type: "text", nullable: false),
                    discord_user_id = table.Column<long>(type: "bigint", nullable: true),
                    squad_id = table.Column<int>(type: "integer", nullable: true),
                    version = table.Column<string>(type: "text", nullable: true),
                    slots = table.Column<string>(type: "jsonb", nullable: false),
                    observed_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    last_seen_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    content_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_refinery_queues", x => new
                    {
                        x.guild_id,
                        x.war_id,
                        x.structure_id,
                        x.user_id,
                    });
                    table.ForeignKey(
                        name: "fk_refinery_queues_structures_guild_id_war_id_structure_id",
                        columns: x => new
                        {
                            x.guild_id,
                            x.war_id,
                            x.structure_id,
                        },
                        principalTable: "structures",
                        principalColumns: new[] { "guild_id", "war_id", "structure_id" }
                    );
                }
            );

            // EF Core cannot declare a partitioned table. The server creates the partitions of a
            // new war (WarRegistry), so the migration creates the partitions of the existing wars.
            migrationBuilder.Sql(
                """
                CREATE TABLE refinery_queue_changes (
                    guild_id     bigint      NOT NULL,
                    war_id       uuid        NOT NULL,
                    structure_id uuid        NOT NULL,
                    user_id      text        NOT NULL,
                    observed_at  timestamptz NOT NULL,
                    last_seen_at timestamptz NOT NULL,
                    upload_id    uuid        NOT NULL,
                    squad_id     integer,
                    version      text,
                    slots        jsonb       NOT NULL,
                    CONSTRAINT pk_refinery_queue_changes
                        PRIMARY KEY (guild_id, war_id, structure_id, user_id, observed_at)
                ) PARTITION BY LIST (war_id);

                CREATE TABLE refinery_submissions (
                    guild_id         bigint      NOT NULL,
                    war_id           uuid        NOT NULL,
                    structure_id     uuid        NOT NULL,
                    user_id          text        NOT NULL,
                    observed_at      timestamptz NOT NULL,
                    recipe           integer     NOT NULL,
                    discord_user_id  bigint,
                    squad_id         integer,
                    version          text,
                    source_code_name text,
                    previous_seen_at timestamptz,
                    submitted        integer     NOT NULL,
                    upload_id        uuid        NOT NULL,
                    CONSTRAINT pk_refinery_submissions
                        PRIMARY KEY (guild_id, war_id, structure_id, user_id, observed_at, recipe)
                ) PARTITION BY LIST (war_id);

                DO $$
                DECLARE war record;
                BEGIN
                    FOR war IN SELECT war_id, war_number FROM wars LOOP
                        EXECUTE format(
                            'CREATE TABLE IF NOT EXISTS refinery_queue_changes_w%s '
                                || 'PARTITION OF refinery_queue_changes FOR VALUES IN (%L)',
                            war.war_number,
                            war.war_id
                        );
                        EXECUTE format(
                            'CREATE TABLE IF NOT EXISTS refinery_submissions_w%s '
                                || 'PARTITION OF refinery_submissions FOR VALUES IN (%L)',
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
            migrationBuilder.DropTable(name: "refinery_queue_changes");

            migrationBuilder.DropTable(name: "refinery_queues");

            migrationBuilder.DropTable(name: "refinery_submissions");
        }
    }
}
