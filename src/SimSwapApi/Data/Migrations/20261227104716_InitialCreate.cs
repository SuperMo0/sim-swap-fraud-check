using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SimSwapApi.Data.Migrations;

/// <inheritdoc />
public partial class InitialCreate : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Added by hand. EF Core sets both only on a database it creates itself; one created beforehand
        // would ignore case in keys and make readers wait for writers.
        migrationBuilder.AlterDatabase(collation: "Latin1_General_100_BIN2");
        migrationBuilder.Sql("ALTER DATABASE CURRENT SET READ_COMMITTED_SNAPSHOT ON", suppressTransaction: true);

        migrationBuilder.CreateTable(
            name: "processed_events",
            columns: table => new
            {
                event_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                processed_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_processed_events", x => x.event_id);
            });

        migrationBuilder.CreateTable(
            name: "sim_cards",
            columns: table => new
            {
                msisdn = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                current_sim_id = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                latest_sim_change = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                last_event_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_sim_cards", x => x.msisdn);
            });

        migrationBuilder.CreateIndex(
            name: "IX_processed_events_processed_at",
            table: "processed_events",
            column: "processed_at");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "processed_events");

        migrationBuilder.DropTable(
            name: "sim_cards");
    }
}
