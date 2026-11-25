using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dictatia.Api.Identity.Infrastructure.Migrations;

partial class Mvp0152DemoData : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "CreationOrigin",
            schema: "dictatia",
            table: "Customers",
            type: "character varying(40)",
            maxLength: 40,
            nullable: false,
            defaultValue: "STANDARD");

        migrationBuilder.AddCheckConstraint(
            name: "CK_Customers_CreationOrigin",
            schema: "dictatia",
            table: "Customers",
            sql: "\"CreationOrigin\" IN ('STANDARD', 'HUMAN_CONFIRMED_AI_PROPOSAL')");

        migrationBuilder.CreateTable(
            name: "DemoDataSeedRecords",
            schema: "dictatia",
            columns: table => new
            {
                Version = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                IdempotencyKey = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                RequestFingerprint = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                SeededByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                SeededAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CustomerCount = table.Column<int>(type: "integer", nullable: false),
                ActivityCount = table.Column<int>(type: "integer", nullable: false),
                ActivityTypeCountsJson = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DemoDataSeedRecords", x => x.Version);
                table.CheckConstraint("CK_DemoDataSeedRecords_Version", "\"Version\" = 'demo-v1'");
                table.ForeignKey(
                    name: "FK_DemoDataSeedRecords_Users_SeededByUserId",
                    column: x => x.SeededByUserId,
                    principalSchema: "dictatia",
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_DemoDataSeedRecords_SeededByUserId",
            schema: "dictatia",
            table: "DemoDataSeedRecords",
            column: "SeededByUserId");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "DemoDataSeedRecords", schema: "dictatia");
        migrationBuilder.DropCheckConstraint(name: "CK_Customers_CreationOrigin", schema: "dictatia", table: "Customers");
        migrationBuilder.DropColumn(name: "CreationOrigin", schema: "dictatia", table: "Customers");
    }
}
