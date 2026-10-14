using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dictatia.Api.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CustomerSearchAndMutationSupport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_CustomerCreationOperations_Scope",
                schema: "dictatia",
                table: "CustomerCreationOperations");

            migrationBuilder.AddColumn<string>(
                name: "SearchLegalName",
                schema: "dictatia",
                table: "Customers",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SearchTradeName",
                schema: "dictatia",
                table: "Customers",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "CustomerId",
                schema: "dictatia",
                table: "CustomerCreationOperations",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "AddressId",
                schema: "dictatia",
                table: "CustomerCreationOperations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TargetCustomerId",
                schema: "dictatia",
                table: "CustomerCreationOperations",
                type: "uuid",
                nullable: true);

            migrationBuilder.Sql("UPDATE \"dictatia\".\"Customers\" SET \"SearchLegalName\" = unaccent(upper(\"LegalName\")), \"SearchTradeName\" = CASE WHEN \"TradeName\" IS NULL THEN NULL ELSE unaccent(upper(\"TradeName\")) END;");
            migrationBuilder.AlterColumn<string>(
                name: "SearchLegalName",
                schema: "dictatia",
                table: "Customers",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(100)",
                oldMaxLength: 100,
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Customers_ListOrder",
                schema: "dictatia",
                table: "Customers",
                columns: new[] { "IsActive", "UpdatedAtUtc", "Id" });

            migrationBuilder.Sql("CREATE INDEX \"IX_Customers_SearchLegalName\" ON \"dictatia\".\"Customers\" USING gin (\"SearchLegalName\" gin_trgm_ops);");
            migrationBuilder.Sql("CREATE INDEX \"IX_Customers_SearchTradeName\" ON \"dictatia\".\"Customers\" USING gin (\"SearchTradeName\" gin_trgm_ops);");

            // PostgreSQL normally treats NULL values as distinct in a unique index.
            // Customer creation has no target customer, so NULLS NOT DISTINCT is
            // required to enforce the same idempotency scope for both operations.
            migrationBuilder.Sql("CREATE UNIQUE INDEX \"UX_CustomerCreationOperations_Scope\" ON \"dictatia\".\"CustomerCreationOperations\" (\"ActorKind\", \"ActorId\", \"Operation\", \"TargetCustomerId\", \"IdempotencyKey\") NULLS NOT DISTINCT;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Customers_ListOrder",
                schema: "dictatia",
                table: "Customers");

            migrationBuilder.Sql("DROP INDEX IF EXISTS \"dictatia\".\"IX_Customers_SearchLegalName\";");
            migrationBuilder.Sql("DROP INDEX IF EXISTS \"dictatia\".\"IX_Customers_SearchTradeName\";");

            migrationBuilder.DropIndex(
                name: "UX_CustomerCreationOperations_Scope",
                schema: "dictatia",
                table: "CustomerCreationOperations");

            migrationBuilder.DropColumn(
                name: "SearchLegalName",
                schema: "dictatia",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "SearchTradeName",
                schema: "dictatia",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "AddressId",
                schema: "dictatia",
                table: "CustomerCreationOperations");

            migrationBuilder.DropColumn(
                name: "TargetCustomerId",
                schema: "dictatia",
                table: "CustomerCreationOperations");

            migrationBuilder.AlterColumn<Guid>(
                name: "CustomerId",
                schema: "dictatia",
                table: "CustomerCreationOperations",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "UX_CustomerCreationOperations_Scope",
                schema: "dictatia",
                table: "CustomerCreationOperations",
                columns: new[] { "ActorKind", "ActorId", "Operation", "IdempotencyKey" },
                unique: true);
        }
    }
}
