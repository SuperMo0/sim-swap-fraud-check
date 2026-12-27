using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SimEventsProducer.Data.Migrations;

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
            name: "idempotency_keys",
            columns: table => new
            {
                client_id = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false),
                key = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false),
                request_hash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                status_code = table.Column<int>(type: "int", nullable: false),
                response_body = table.Column<string>(type: "nvarchar(max)", nullable: false),
                response_headers = table.Column<string>(type: "nvarchar(max)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_idempotency_keys", x => new { x.client_id, x.key })
                    .Annotation("SqlServer:Clustered", false);
            });

        migrationBuilder.CreateTable(
            name: "outbox",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                event_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                topic = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false),
                key = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false),
                payload = table.Column<byte[]>(type: "varbinary(max)", nullable: false),
                trace_context = table.Column<string>(type: "nvarchar(max)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                published_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                parked_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                attempts = table.Column<int>(type: "int", nullable: false),
                last_error = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_outbox", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "subscribers",
            columns: table => new
            {
                msisdn = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                sim_id = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                version = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_subscribers", x => x.msisdn);
            });

        migrationBuilder.CreateIndex(
            name: "IX_idempotency_keys_expires_at",
            table: "idempotency_keys",
            column: "expires_at");

        migrationBuilder.CreateIndex(
            name: "IX_outbox_event_id",
            table: "outbox",
            column: "event_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_outbox_pending",
            table: "outbox",
            column: "id",
            filter: "published_at IS NULL AND parked_at IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "idempotency_keys");

        migrationBuilder.DropTable(
            name: "outbox");

        migrationBuilder.DropTable(
            name: "subscribers");
    }
}
