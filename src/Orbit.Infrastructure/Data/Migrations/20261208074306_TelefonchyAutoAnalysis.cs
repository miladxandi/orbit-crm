using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Orbit.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class TelefonchyAutoAnalysis : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // defaultValue backs the one settings row already on a live server with "on", which is what the
            // feature promises; inserts always carry the entity value, so the column default is never read.
            migrationBuilder.AddColumn<bool>(
                name: "AutoAnalysis",
                table: "TelefonchySettings",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AutoAnalysis",
                table: "TelefonchySettings");
        }
    }
}
