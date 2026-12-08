using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Custos.Server.Storage.Migrations
{
    /// <summary>The production of the factories (issue #289): the batches of the players, the
    /// count of batches in the queues (before: orders), and the all-time points of each
    /// leaderboard (uploads, and production in total and for each category). The points before
    /// are the points of the upload board.</summary>
    public partial class ProductionTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(name: "pk_member_points", table: "member_points");

            migrationBuilder.RenameColumn(
                name: "orders",
                table: "structure_factory_queues",
                newName: "batches"
            );

            migrationBuilder.RenameColumn(
                name: "orders",
                table: "structure_factory_queue_changes",
                newName: "batches"
            );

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

            // EF Core cannot declare a partitioned table. The server creates the partitions of a
            // new war (WarRegistry), so the migration creates the partitions of the existing wars.
            migrationBuilder.Sql(
                """
                CREATE TABLE structure_factory_batches (
                    guild_id        bigint      NOT NULL,
                    war_id          uuid        NOT NULL,
                    structure_id    uuid        NOT NULL,
                    user_id         text        NOT NULL,
                    category        text        NOT NULL,
                    started_at      timestamptz NOT NULL,
                    item            smallint    NOT NULL,
                    discord_user_id bigint,
                    version         text,
                    code_name       text,
                    crates          smallint    NOT NULL,
                    finished_at     timestamptz NOT NULL,
                    last_seen_at    timestamptz NOT NULL,
                    last_seconds    integer     NOT NULL,
                    upload_id       uuid        NOT NULL,
                    CONSTRAINT pk_structure_factory_batches PRIMARY KEY
                        (guild_id, war_id, structure_id, user_id, category, started_at, item)
                ) PARTITION BY LIST (war_id);

                DO $$
                DECLARE
                    war record;
                BEGIN
                    FOR war IN SELECT war_id, war_number FROM wars LOOP
                        EXECUTE format(
                            'CREATE TABLE IF NOT EXISTS %I PARTITION OF %I FOR VALUES IN (%L)',
                            'structure_factory_batches_w' || war.war_number,
                            'structure_factory_batches',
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
            migrationBuilder.DropTable(name: "structure_factory_batches");

            migrationBuilder.Sql("DELETE FROM member_points WHERE board <> 'uploads';");

            migrationBuilder.DropPrimaryKey(name: "pk_member_points", table: "member_points");

            migrationBuilder.DropColumn(name: "board", table: "member_points");

            migrationBuilder.RenameColumn(
                name: "batches",
                table: "structure_factory_queues",
                newName: "orders"
            );

            migrationBuilder.RenameColumn(
                name: "batches",
                table: "structure_factory_queue_changes",
                newName: "orders"
            );

            migrationBuilder.AddPrimaryKey(
                name: "pk_member_points",
                table: "member_points",
                columns: new[] { "guild_id", "discord_user_id" }
            );
        }
    }
}
