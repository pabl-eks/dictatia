using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dictatia.Api.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CustomersFoundation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS pg_trgm;");
            migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS unaccent;");

            migrationBuilder.CreateTable(
                name: "CustomerCreationOperations",
                schema: "dictatia",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorKind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: false),
                    Operation = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    IdempotencyKey = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    RequestFingerprint = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustomerCreationOperations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Customers",
                schema: "dictatia",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    LegalName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    TradeName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    TaxIdentifier = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    TaxCountryCode = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    NormalizedLegalName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    NormalizedTaxIdentifier = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                    Phone = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    Website = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    Notes = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedByIntegrationId = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedByIntegrationId = table.Column<Guid>(type: "uuid", nullable: true),
                    ConcurrencyToken = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Customers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Customers_Integrations_CreatedByIntegrationId",
                        column: x => x.CreatedByIntegrationId,
                        principalSchema: "dictatia",
                        principalTable: "Integrations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Customers_Integrations_UpdatedByIntegrationId",
                        column: x => x.UpdatedByIntegrationId,
                        principalSchema: "dictatia",
                        principalTable: "Integrations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Customers_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalSchema: "dictatia",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Customers_Users_UpdatedByUserId",
                        column: x => x.UpdatedByUserId,
                        principalSchema: "dictatia",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "CustomerAddresses",
                schema: "dictatia",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Label = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    AddressLine1 = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    AddressLine2 = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    AddressLine3 = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    PostalCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Locality = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Province = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    CountryCode = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    IsPrimary = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedByIntegrationId = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedByIntegrationId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustomerAddresses", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CustomerAddresses_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalSchema: "dictatia",
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CustomerAddresses_Integrations_CreatedByIntegrationId",
                        column: x => x.CreatedByIntegrationId,
                        principalSchema: "dictatia",
                        principalTable: "Integrations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CustomerAddresses_Integrations_UpdatedByIntegrationId",
                        column: x => x.UpdatedByIntegrationId,
                        principalSchema: "dictatia",
                        principalTable: "Integrations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CustomerAddresses_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalSchema: "dictatia",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CustomerAddresses_Users_UpdatedByUserId",
                        column: x => x.UpdatedByUserId,
                        principalSchema: "dictatia",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CustomerAddresses_CreatedByIntegrationId",
                schema: "dictatia",
                table: "CustomerAddresses",
                column: "CreatedByIntegrationId");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerAddresses_CreatedByUserId",
                schema: "dictatia",
                table: "CustomerAddresses",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerAddresses_UpdatedByIntegrationId",
                schema: "dictatia",
                table: "CustomerAddresses",
                column: "UpdatedByIntegrationId");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerAddresses_UpdatedByUserId",
                schema: "dictatia",
                table: "CustomerAddresses",
                column: "UpdatedByUserId");

            migrationBuilder.CreateIndex(
                name: "UX_CustomerAddresses_Primary",
                schema: "dictatia",
                table: "CustomerAddresses",
                column: "CustomerId",
                unique: true,
                filter: "\"IsPrimary\" = TRUE");

            migrationBuilder.CreateIndex(
                name: "UX_CustomerCreationOperations_Scope",
                schema: "dictatia",
                table: "CustomerCreationOperations",
                columns: new[] { "ActorKind", "ActorId", "Operation", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Customers_CreatedByIntegrationId",
                schema: "dictatia",
                table: "Customers",
                column: "CreatedByIntegrationId");

            migrationBuilder.CreateIndex(
                name: "IX_Customers_CreatedByUserId",
                schema: "dictatia",
                table: "Customers",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Customers_UpdatedByIntegrationId",
                schema: "dictatia",
                table: "Customers",
                column: "UpdatedByIntegrationId");

            migrationBuilder.CreateIndex(
                name: "IX_Customers_UpdatedByUserId",
                schema: "dictatia",
                table: "Customers",
                column: "UpdatedByUserId");

            migrationBuilder.CreateIndex(
                name: "UX_Customers_FiscalIdentity",
                schema: "dictatia",
                table: "Customers",
                columns: new[] { "TaxCountryCode", "NormalizedLegalName", "NormalizedTaxIdentifier" },
                unique: true,
                filter: "\"NormalizedTaxIdentifier\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CustomerAddresses",
                schema: "dictatia");

            migrationBuilder.DropTable(
                name: "CustomerCreationOperations",
                schema: "dictatia");

            migrationBuilder.DropTable(
                name: "Customers",
                schema: "dictatia");
        }
    }
}
