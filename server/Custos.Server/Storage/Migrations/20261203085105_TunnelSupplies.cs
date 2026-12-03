using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Custos.Server.Storage.Migrations
{
    /// <inheritdoc />
    public partial class TunnelSupplies : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "supplies",
                table: "tunnels",
                type: "integer",
                nullable: true
            );

            migrationBuilder.AddColumn<int>(
                name: "supplies",
                table: "tunnel_changes",
                type: "integer",
                nullable: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "supplies", table: "tunnels");

            migrationBuilder.DropColumn(name: "supplies", table: "tunnel_changes");
        }
    }
}
