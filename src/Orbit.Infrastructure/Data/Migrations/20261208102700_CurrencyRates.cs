using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Orbit.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class CurrencyRates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // An empty source is not a missing one: FxRateProviders.Resolve treats it as the built-in default,
            // which is what the seeded workspaces want.
            migrationBuilder.AddColumn<string>(
                name: "RatesSource",
                table: "WorkspaceSettings",
                type: "varchar(300)",
                maxLength: 300,
                nullable: false,
                defaultValue: "")
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.AddColumn<bool>(
                name: "RatesAutoRefresh",
                table: "WorkspaceSettings",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "CurrencyRates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    CurrencyCode = table.Column<string>(type: "varchar(3)", maxLength: 3, nullable: false),
                    ToDefaultRate = table.Column<decimal>(type: "decimal(20,8)", nullable: false),
                    Source = table.Column<string>(type: "varchar(120)", maxLength: 120, nullable: false),
                    FetchedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    SourceNote = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    PreviousRate = table.Column<decimal>(type: "decimal(20,8)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CurrencyRates", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_CurrencyRates_CurrencyCode_FetchedAtUtc",
                table: "CurrencyRates",
                columns: new[] { "CurrencyCode", "FetchedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CurrencyRates");

            migrationBuilder.DropColumn(
                name: "RatesSource",
                table: "WorkspaceSettings");

            migrationBuilder.DropColumn(
                name: "RatesAutoRefresh",
                table: "WorkspaceSettings");
        }
    }
}
