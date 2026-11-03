using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dictatia.Api.Identity.Infrastructure.Migrations;

public partial class AiJobWorkerAndResult : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "LeaseExpiresAtUtc",
            schema: "dictatia",
            table: "AIJobs",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "LeaseGeneration",
            schema: "dictatia",
            table: "AIJobs",
            type: "bigint",
            nullable: false,
            defaultValue: 0L);

        migrationBuilder.AddColumn<Guid>(
            name: "LeaseOwnerId",
            schema: "dictatia",
            table: "AIJobs",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ResultJson",
            schema: "dictatia",
            table: "AIJobs",
            type: "jsonb",
            nullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "CK_AIJobs_LeaseState",
            schema: "dictatia",
            table: "AIJobs",
            sql: "((\"Status\" = 'PROCESSING' AND \"LeaseOwnerId\" IS NOT NULL AND \"LeaseExpiresAtUtc\" IS NOT NULL) OR (\"Status\" <> 'PROCESSING' AND \"LeaseOwnerId\" IS NULL AND \"LeaseExpiresAtUtc\" IS NULL))");

        migrationBuilder.AddCheckConstraint(
            name: "CK_AIJobs_LeaseGeneration",
            schema: "dictatia",
            table: "AIJobs",
            sql: "\"LeaseGeneration\" >= 0");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint("CK_AIJobs_LeaseState", "AIJobs", "dictatia");
        migrationBuilder.DropCheckConstraint("CK_AIJobs_LeaseGeneration", "AIJobs", "dictatia");
        migrationBuilder.DropColumn("LeaseExpiresAtUtc", "AIJobs", "dictatia");
        migrationBuilder.DropColumn("LeaseGeneration", "AIJobs", "dictatia");
        migrationBuilder.DropColumn("LeaseOwnerId", "AIJobs", "dictatia");
        migrationBuilder.DropColumn("ResultJson", "AIJobs", "dictatia");
    }
}
