using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Custos.Server.Storage.Migrations
{
    /// <inheritdoc />
    public partial class Facilities : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "facilities",
                columns: table => new
                {
                    guild_id = table.Column<long>(type: "bigint", nullable: false),
                    war_id = table.Column<Guid>(type: "uuid", nullable: false),
                    structure_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<string>(type: "text", nullable: true),
                    production = table.Column<short>(type: "smallint", nullable: false),
                    modification = table.Column<short>(type: "smallint", nullable: false),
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
                    table.PrimaryKey("pk_facilities", x => new
                    {
                        x.guild_id,
                        x.war_id,
                        x.structure_id,
                    });
                    table.ForeignKey(
                        name: "fk_facilities_structures_guild_id_war_id_structure_id",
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

            // EF Core cannot declare a partitioned table. The server creates the partition of a
            // new war (WarRegistry), so the migration creates the partitions of the existing wars.
            migrationBuilder.Sql(
                """
                CREATE TABLE facility_changes (
                    guild_id     bigint      NOT NULL,
                    war_id       uuid        NOT NULL,
                    structure_id uuid        NOT NULL,
                    observed_at  timestamptz NOT NULL,
                    last_seen_at timestamptz NOT NULL,
                    upload_id    uuid        NOT NULL,
                    version      text,
                    production   smallint    NOT NULL,
                    modification smallint    NOT NULL,
                    CONSTRAINT pk_facility_changes
                        PRIMARY KEY (guild_id, war_id, structure_id, observed_at)
                ) PARTITION BY LIST (war_id);

                DO $$
                DECLARE war record;
                BEGIN
                    FOR war IN SELECT war_id, war_number FROM wars LOOP
                        EXECUTE format(
                            'CREATE TABLE IF NOT EXISTS facility_changes_w%s '
                                || 'PARTITION OF facility_changes FOR VALUES IN (%L)',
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
            migrationBuilder.DropTable(name: "facilities");

            migrationBuilder.DropTable(name: "facility_changes");
        }
    }
}
