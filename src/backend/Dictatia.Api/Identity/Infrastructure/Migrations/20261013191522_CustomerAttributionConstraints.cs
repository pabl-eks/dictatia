using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dictatia.Api.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CustomerAttributionConstraints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddCheckConstraint(
                name: "CK_Customers_CreatedActor",
                schema: "dictatia",
                table: "Customers",
                sql: "((\"CreatedByUserId\" IS NOT NULL AND \"CreatedByIntegrationId\" IS NULL) OR (\"CreatedByUserId\" IS NULL AND \"CreatedByIntegrationId\" IS NOT NULL))");
            migrationBuilder.AddCheckConstraint(
                name: "CK_Customers_UpdatedActor",
                schema: "dictatia",
                table: "Customers",
                sql: "((\"UpdatedByUserId\" IS NOT NULL AND \"UpdatedByIntegrationId\" IS NULL) OR (\"UpdatedByUserId\" IS NULL AND \"UpdatedByIntegrationId\" IS NOT NULL))");
            migrationBuilder.AddCheckConstraint(
                name: "CK_CustomerAddresses_CreatedActor",
                schema: "dictatia",
                table: "CustomerAddresses",
                sql: "((\"CreatedByUserId\" IS NOT NULL AND \"CreatedByIntegrationId\" IS NULL) OR (\"CreatedByUserId\" IS NULL AND \"CreatedByIntegrationId\" IS NOT NULL))");
            migrationBuilder.AddCheckConstraint(
                name: "CK_CustomerAddresses_UpdatedActor",
                schema: "dictatia",
                table: "CustomerAddresses",
                sql: "((\"UpdatedByUserId\" IS NOT NULL AND \"UpdatedByIntegrationId\" IS NULL) OR (\"UpdatedByUserId\" IS NULL AND \"UpdatedByIntegrationId\" IS NOT NULL))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint("CK_CustomerAddresses_UpdatedActor", "CustomerAddresses", "dictatia");
            migrationBuilder.DropCheckConstraint("CK_CustomerAddresses_CreatedActor", "CustomerAddresses", "dictatia");
            migrationBuilder.DropCheckConstraint("CK_Customers_UpdatedActor", "Customers", "dictatia");
            migrationBuilder.DropCheckConstraint("CK_Customers_CreatedActor", "Customers", "dictatia");
        }
    }
}
