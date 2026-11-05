using Microsoft.EntityFrameworkCore.Migrations;

namespace Dictatia.Api.Identity.Infrastructure.Migrations;

public partial class AiJobProviderFailureCodes : Migration
{
    private const string FailureCodeConstraint = "\"LastFailureCode\" IS NULL OR \"LastFailureCode\" IN ('provider_failure', 'provider_timeout', 'worker_interrupted', 'source_unavailable', 'source_incompatible', 'owner_inactive', 'partial_result_invalid', 'provider_output_invalid', 'result_too_large', 'provider_rate_limited', 'provider_authentication_failed', 'provider_request_rejected', 'provider_audio_limit_exceeded')";
    private const string LegacyFailureCodeConstraint = "\"LastFailureCode\" IS NULL OR \"LastFailureCode\" IN ('provider_failure', 'provider_timeout', 'worker_interrupted', 'source_unavailable', 'source_incompatible', 'owner_inactive', 'partial_result_invalid', 'provider_output_invalid', 'result_too_large')";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint("CK_AIJobs_FailureCode", "AIJobs", "dictatia");
        migrationBuilder.AddCheckConstraint(
            name: "CK_AIJobs_FailureCode",
            schema: "dictatia",
            table: "AIJobs",
            sql: FailureCodeConstraint);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            UPDATE "dictatia"."AIJobs"
            SET "LastFailureCode" = 'provider_failure'
            WHERE "LastFailureCode" IN (
                'provider_rate_limited',
                'provider_authentication_failed',
                'provider_request_rejected',
                'provider_audio_limit_exceeded');
            """);
        migrationBuilder.DropCheckConstraint("CK_AIJobs_FailureCode", "AIJobs", "dictatia");
        migrationBuilder.AddCheckConstraint(
            name: "CK_AIJobs_FailureCode",
            schema: "dictatia",
            table: "AIJobs",
            sql: LegacyFailureCodeConstraint);
    }
}
