using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Custos.Server.Storage.Migrations
{
    /// <summary>
    /// The facet tables of <c>structures</c> with the prefix <c>structure_</c>: the fields, the
    /// factory queues, and the refinery queues are new; the tunnels and the facilities of the
    /// pre-releases get the new names, with their keys and war partitions; the tunnels get the
    /// supplies.
    /// </summary>
    public partial class StructureFacets : Migration
    {
        /// <summary>The tables of the pre-releases.</summary>
        private static readonly string[] Renamed =
        [
            "tunnels",
            "tunnel_changes",
            "facilities",
            "facility_changes",
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var table in Renamed)
                migrationBuilder.Sql(Rename(table, $"structure_{table}"));

            migrationBuilder.AddColumn<int>(
                name: "supplies",
                table: "structure_tunnels",
                type: "integer",
                nullable: true
            );

            migrationBuilder.AddColumn<int>(
                name: "supplies",
                table: "structure_tunnel_changes",
                type: "integer",
                nullable: true
            );

            migrationBuilder.CreateTable(
                name: "structure_factory_queues",
                columns: table => new
                {
                    guild_id = table.Column<long>(type: "bigint", nullable: false),
                    war_id = table.Column<Guid>(type: "uuid", nullable: false),
                    structure_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<string>(type: "text", nullable: true),
                    orders = table.Column<short[]>(type: "smallint[]", nullable: false),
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
                    table.PrimaryKey("pk_structure_factory_queues", x => new
                    {
                        x.guild_id,
                        x.war_id,
                        x.structure_id,
                    });
                    table.ForeignKey(
                        name: "fk_structure_factory_queues_structures",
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

            migrationBuilder.CreateTable(
                name: "structure_fields",
                columns: table => new
                {
                    guild_id = table.Column<long>(type: "bigint", nullable: false),
                    war_id = table.Column<Guid>(type: "uuid", nullable: false),
                    structure_id = table.Column<Guid>(type: "uuid", nullable: false),
                    nodes = table.Column<short>(type: "smallint", nullable: false),
                    stored = table.Column<int>(type: "integer", nullable: false),
                    depleted_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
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
                    table.PrimaryKey("pk_structure_fields", x => new
                    {
                        x.guild_id,
                        x.war_id,
                        x.structure_id,
                    });
                    table.ForeignKey(
                        name: "fk_structure_fields_structures_guild_id_war_id_structure_id",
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

            migrationBuilder.CreateTable(
                name: "structure_refinery_queues",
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
                    table.PrimaryKey("pk_structure_refinery_queues", x => new
                    {
                        x.guild_id,
                        x.war_id,
                        x.structure_id,
                        x.user_id,
                    });
                    table.ForeignKey(
                        name: "fk_structure_refinery_queues_structures",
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
                CREATE TABLE structure_field_changes (
                    guild_id     bigint      NOT NULL,
                    war_id       uuid        NOT NULL,
                    structure_id uuid        NOT NULL,
                    observed_at  timestamptz NOT NULL,
                    last_seen_at timestamptz NOT NULL,
                    upload_id    uuid        NOT NULL,
                    nodes        smallint    NOT NULL,
                    stored       integer     NOT NULL,
                    CONSTRAINT pk_structure_field_changes
                        PRIMARY KEY (guild_id, war_id, structure_id, observed_at)
                ) PARTITION BY LIST (war_id);

                CREATE TABLE structure_factory_queue_changes (
                    guild_id     bigint      NOT NULL,
                    war_id       uuid        NOT NULL,
                    structure_id uuid        NOT NULL,
                    observed_at  timestamptz NOT NULL,
                    last_seen_at timestamptz NOT NULL,
                    upload_id    uuid        NOT NULL,
                    version      text,
                    orders       smallint[]  NOT NULL,
                    CONSTRAINT pk_structure_factory_queue_changes
                        PRIMARY KEY (guild_id, war_id, structure_id, observed_at)
                ) PARTITION BY LIST (war_id);

                CREATE TABLE structure_refinery_queue_changes (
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
                    CONSTRAINT pk_structure_refinery_queue_changes
                        PRIMARY KEY (guild_id, war_id, structure_id, user_id, observed_at)
                ) PARTITION BY LIST (war_id);

                CREATE TABLE structure_refinery_submissions (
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
                    estimated        integer     NOT NULL,
                    upload_id        uuid        NOT NULL,
                    CONSTRAINT pk_structure_refinery_submissions
                        PRIMARY KEY (guild_id, war_id, structure_id, user_id, observed_at, recipe)
                ) PARTITION BY LIST (war_id);

                DO $$
                DECLARE
                    war record;
                    parent text;
                BEGIN
                    FOR war IN SELECT war_id, war_number FROM wars LOOP
                        FOREACH parent IN ARRAY ARRAY[
                            'structure_field_changes',
                            'structure_factory_queue_changes',
                            'structure_refinery_queue_changes',
                            'structure_refinery_submissions'
                        ] LOOP
                            EXECUTE format(
                                'CREATE TABLE IF NOT EXISTS %I PARTITION OF %I FOR VALUES IN (%L)',
                                parent || '_w' || war.war_number,
                                parent,
                                war.war_id
                            );
                        END LOOP;
                    END LOOP;
                END
                $$;
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "structure_factory_queue_changes");

            migrationBuilder.DropTable(name: "structure_factory_queues");

            migrationBuilder.DropTable(name: "structure_field_changes");

            migrationBuilder.DropTable(name: "structure_fields");

            migrationBuilder.DropTable(name: "structure_refinery_queue_changes");

            migrationBuilder.DropTable(name: "structure_refinery_queues");

            migrationBuilder.DropTable(name: "structure_refinery_submissions");

            migrationBuilder.DropColumn(name: "supplies", table: "structure_tunnels");

            migrationBuilder.DropColumn(name: "supplies", table: "structure_tunnel_changes");

            foreach (var table in Renamed)
                migrationBuilder.Sql(Rename($"structure_{table}", table));
        }

        /// <summary>
        /// Renames a table and each constraint with its name: the keys and, in PostgreSQL 18, the
        /// constraints <c>NOT NULL</c>. The rename of a constraint also renames it in the
        /// partitions. A history table also has a partition for each war,
        /// <c>&lt;table&gt;_w&lt;war&gt;</c>, with its primary key <c>&lt;partition&gt;_pkey</c>.
        /// </summary>
        private static string Rename(string from, string to) => $$"""
            ALTER TABLE {{from}} RENAME TO {{to}};

            DO $$
            DECLARE r record;
            BEGIN
                FOR r IN
                    SELECT conname FROM pg_constraint
                    WHERE conrelid = '{{to}}'::regclass AND strpos(conname, '{{from}}') > 0
                LOOP
                    EXECUTE format(
                        'ALTER TABLE {{to}} RENAME CONSTRAINT %I TO %I',
                        r.conname,
                        replace(r.conname, '{{from}}', '{{to}}')
                    );
                END LOOP;
                FOR r IN
                    SELECT c.relname FROM pg_inherits i JOIN pg_class c ON c.oid = i.inhrelid
                    WHERE i.inhparent = '{{to}}'::regclass
                LOOP
                    EXECUTE format(
                        'ALTER INDEX %I RENAME TO %I',
                        r.relname || '_pkey',
                        replace(r.relname, '{{from}}', '{{to}}') || '_pkey'
                    );
                    EXECUTE format(
                        'ALTER TABLE %I RENAME TO %I',
                        r.relname,
                        replace(r.relname, '{{from}}', '{{to}}')
                    );
                END LOOP;
            END
            $$;
            """;
    }
}
