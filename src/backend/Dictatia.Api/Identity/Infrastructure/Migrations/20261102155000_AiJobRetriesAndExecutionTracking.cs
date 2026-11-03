using Microsoft.EntityFrameworkCore.Migrations;

namespace Dictatia.Api.Identity.Infrastructure.Migrations;

public partial class AiJobRetriesAndExecutionTracking : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(
            name: "ExecutionNumber",
            schema: "dictatia",
            table: "AIJobs",
            type: "bigint",
            nullable: false,
            defaultValue: 1L);

        migrationBuilder.AddColumn<int>(
            name: "AutomaticAttemptsInExecution",
            schema: "dictatia",
            table: "AIJobs",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<long>(
            name: "TotalAutomaticAttempts",
            schema: "dictatia",
            table: "AIJobs",
            type: "bigint",
            nullable: false,
            defaultValue: 0L);

        migrationBuilder.AddColumn<DateTime>(
            name: "NextAttemptAtUtc",
            schema: "dictatia",
            table: "AIJobs",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "LastFailureCode",
            schema: "dictatia",
            table: "AIJobs",
            type: "character varying(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "LastFailureRecoverable",
            schema: "dictatia",
            table: "AIJobs",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddCheckConstraint(
            name: "CK_AIJobs_AttemptCounters",
            schema: "dictatia",
            table: "AIJobs",
            sql: "\"ExecutionNumber\" >= 1 AND \"AutomaticAttemptsInExecution\" BETWEEN 0 AND 3 AND \"TotalAutomaticAttempts\" >= \"AutomaticAttemptsInExecution\"");

        migrationBuilder.AddCheckConstraint(
            name: "CK_AIJobs_FailureCode",
            schema: "dictatia",
            table: "AIJobs",
            sql: "\"LastFailureCode\" IS NULL OR \"LastFailureCode\" IN ('provider_failure', 'provider_timeout', 'worker_interrupted', 'source_unavailable', 'source_incompatible', 'owner_inactive', 'partial_result_invalid', 'provider_output_invalid', 'result_too_large')");

        migrationBuilder.AddCheckConstraint(
            name: "CK_AIJobs_NextAttemptState",
            schema: "dictatia",
            table: "AIJobs",
            sql: "\"NextAttemptAtUtc\" IS NULL OR \"Status\" = 'PENDING'");

        migrationBuilder.AddCheckConstraint(
            name: "CK_AIJobs_FailureRecoverability",
            schema: "dictatia",
            table: "AIJobs",
            sql: "\"LastFailureCode\" IS NOT NULL OR \"LastFailureRecoverable\" = FALSE");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint("CK_AIJobs_AttemptCounters", "AIJobs", "dictatia");
        migrationBuilder.DropCheckConstraint("CK_AIJobs_FailureCode", "AIJobs", "dictatia");
        migrationBuilder.DropCheckConstraint("CK_AIJobs_NextAttemptState", "AIJobs", "dictatia");
        migrationBuilder.DropCheckConstraint("CK_AIJobs_FailureRecoverability", "AIJobs", "dictatia");
        migrationBuilder.DropColumn("ExecutionNumber", "AIJobs", "dictatia");
        migrationBuilder.DropColumn("AutomaticAttemptsInExecution", "AIJobs", "dictatia");
        migrationBuilder.DropColumn("TotalAutomaticAttempts", "AIJobs", "dictatia");
        migrationBuilder.DropColumn("NextAttemptAtUtc", "AIJobs", "dictatia");
        migrationBuilder.DropColumn("LastFailureCode", "AIJobs", "dictatia");
        migrationBuilder.DropColumn("LastFailureRecoverable", "AIJobs", "dictatia");
    }
}
