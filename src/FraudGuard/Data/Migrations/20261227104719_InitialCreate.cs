using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FraudGuard.Data.Migrations;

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
            name: "accounts",
            columns: table => new
            {
                phone_number = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                display_name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                password_hash = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_accounts", x => x.phone_number);
            });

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
            name: "sessions",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                phone_number = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                revoked_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                revoked_reason = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_sessions", x => x.id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_sessions_phone_number",
            table: "sessions",
            column: "phone_number",
            filter: "revoked_at IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "accounts");

        migrationBuilder.DropTable(
            name: "processed_events");

        migrationBuilder.DropTable(
            name: "sessions");
    }
}
