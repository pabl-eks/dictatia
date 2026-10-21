using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dictatia.Api.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CommitmentActivityCustomerIntegrity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1
                        FROM "dictatia"."Commitments" AS commitment
                        LEFT JOIN "dictatia"."Activities" AS activity ON activity."Id" = commitment."ActivityId"
                        WHERE commitment."ActivityId" IS NOT NULL
                          AND (commitment."CustomerId" IS NULL
                               OR activity."Id" IS NULL
                               OR activity."CustomerId" <> commitment."CustomerId")
                    ) THEN
                        RAISE EXCEPTION 'Commitments contain inconsistent ActivityId and CustomerId values. Correct those rows before applying CommitmentActivityCustomerIntegrity.';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_Commitments_Activities_ActivityId",
                schema: "dictatia",
                table: "Commitments");

            migrationBuilder.CreateIndex(
                name: "IX_Commitments_ActivityId_CustomerId",
                schema: "dictatia",
                table: "Commitments",
                columns: new[] { "ActivityId", "CustomerId" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Commitments_ActivityRequiresCustomer",
                schema: "dictatia",
                table: "Commitments",
                sql: "\"ActivityId\" IS NULL OR \"CustomerId\" IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_Commitments_Activities_ActivityId_CustomerId",
                schema: "dictatia",
                table: "Commitments",
                columns: new[] { "ActivityId", "CustomerId" },
                principalSchema: "dictatia",
                principalTable: "Activities",
                principalColumns: new[] { "Id", "CustomerId" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Commitments_Activities_ActivityId_CustomerId",
                schema: "dictatia",
                table: "Commitments");

            migrationBuilder.DropIndex(
                name: "IX_Commitments_ActivityId_CustomerId",
                schema: "dictatia",
                table: "Commitments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Commitments_ActivityRequiresCustomer",
                schema: "dictatia",
                table: "Commitments");

            migrationBuilder.AddForeignKey(
                name: "FK_Commitments_Activities_ActivityId",
                schema: "dictatia",
                table: "Commitments",
                column: "ActivityId",
                principalSchema: "dictatia",
                principalTable: "Activities",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
