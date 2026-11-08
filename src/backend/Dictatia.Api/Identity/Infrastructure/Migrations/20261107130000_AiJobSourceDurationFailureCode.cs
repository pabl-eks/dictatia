using Microsoft.EntityFrameworkCore.Migrations;

namespace Dictatia.Api.Identity.Infrastructure.Migrations;

public partial class AiJobSourceDurationFailureCode : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_AIJobs_FailureCode",
            schema: "dictatia",
            table: "AIJobs");
        migrationBuilder.AddCheckConstraint(
            name: "CK_AIJobs_FailureCode",
            schema: "dictatia",
            table: "AIJobs",
            sql: "\"LastFailureCode\" IS NULL OR \"LastFailureCode\" IN ('provider_failure', 'provider_timeout', 'worker_interrupted', 'source_unavailable', 'source_incompatible', 'owner_inactive', 'partial_result_invalid', 'provider_output_invalid', 'result_too_large', 'provider_rate_limited', 'provider_authentication_failed', 'provider_request_rejected', 'provider_audio_limit_exceeded', 'ai_job_source_duration_exceeded')");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_AIJobs_FailureCode",
            schema: "dictatia",
            table: "AIJobs");
        migrationBuilder.AddCheckConstraint(
            name: "CK_AIJobs_FailureCode",
            schema: "dictatia",
            table: "AIJobs",
            sql: "\"LastFailureCode\" IS NULL OR \"LastFailureCode\" IN ('provider_failure', 'provider_timeout', 'worker_interrupted', 'source_unavailable', 'source_incompatible', 'owner_inactive', 'partial_result_invalid', 'provider_output_invalid', 'result_too_large', 'provider_rate_limited', 'provider_authentication_failed', 'provider_request_rejected', 'provider_audio_limit_exceeded')");
    }
}
