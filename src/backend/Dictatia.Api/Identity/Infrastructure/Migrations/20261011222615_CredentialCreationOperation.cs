using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dictatia.Api.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CredentialCreationOperation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CreationOperation",
                schema: "dictatia",
                table: "IntegrationCredentials",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "credential.create");

            // Existing bootstrap credentials reuse the integration's
            // idempotency key. Mark only the earliest matching credential per
            // integration: CreatedByUserId is nullable with SetNull, and an
            // administrator deleted before migration could otherwise leave
            // multiple legacy rows that compare equal under the new index.
            migrationBuilder.Sql(
                """
                WITH bootstrap_credentials AS (
                    SELECT DISTINCT ON (integration."Id") credential."Id"
                    FROM dictatia."IntegrationCredentials" AS credential
                    JOIN dictatia."Integrations" AS integration
                      ON integration."Id" = credential."IntegrationId"
                    WHERE integration."CreatedByUserId" IS NOT DISTINCT FROM credential."CreatedByUserId"
                      AND integration."CreationIdempotencyKey" = credential."CreationIdempotencyKey"
                    ORDER BY integration."Id", credential."CreatedAtUtc", credential."Id"
                )
                UPDATE dictatia."IntegrationCredentials" AS credential
                SET "CreationOperation" = 'integration.create'
                WHERE credential."Id" IN (SELECT "Id" FROM bootstrap_credentials);
                """);

            migrationBuilder.DropIndex(
                name: "UX_IntegrationCredentials_CreationIdempotency",
                schema: "dictatia",
                table: "IntegrationCredentials");

            migrationBuilder.CreateIndex(
                name: "UX_IntegrationCredentials_CreationIdempotency",
                schema: "dictatia",
                table: "IntegrationCredentials",
                columns: new[] { "IntegrationId", "CreatedByUserId", "CreationOperation", "CreationIdempotencyKey" },
                unique: true);

            migrationBuilder.AlterColumn<string>(
                name: "CreationOperation",
                schema: "dictatia",
                table: "IntegrationCredentials",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(64)",
                oldMaxLength: 64,
                oldDefaultValue: "credential.create");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_IntegrationCredentials_CreationIdempotency",
                schema: "dictatia",
                table: "IntegrationCredentials");

            migrationBuilder.DropColumn(
                name: "CreationOperation",
                schema: "dictatia",
                table: "IntegrationCredentials");

            migrationBuilder.CreateIndex(
                name: "UX_IntegrationCredentials_CreationIdempotency",
                schema: "dictatia",
                table: "IntegrationCredentials",
                columns: new[] { "IntegrationId", "CreatedByUserId", "CreationIdempotencyKey" },
                unique: true);
        }
    }
}
