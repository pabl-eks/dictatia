using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dictatia.Api.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Mvp014LocationCoordinates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "Latitude",
                schema: "dictatia",
                table: "CustomerAddresses",
                type: "numeric(9,6)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Longitude",
                schema: "dictatia",
                table: "CustomerAddresses",
                type: "numeric(9,6)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Latitude",
                schema: "dictatia",
                table: "Activities",
                type: "numeric(9,6)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Longitude",
                schema: "dictatia",
                table: "Activities",
                type: "numeric(9,6)",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_CustomerAddresses_Coordinates",
                schema: "dictatia",
                table: "CustomerAddresses",
                columns: new[] { "Latitude", "Longitude" },
                filter: "\"Latitude\" IS NOT NULL AND \"Longitude\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CustomerAddresses_CoordinatesPair",
                schema: "dictatia",
                table: "CustomerAddresses",
                sql: "((\"Latitude\" IS NULL AND \"Longitude\" IS NULL) OR (\"Latitude\" IS NOT NULL AND \"Longitude\" IS NOT NULL AND \"Latitude\" BETWEEN -90 AND 90 AND \"Longitude\" BETWEEN -180 AND 180))");

            migrationBuilder.CreateIndex(
                name: "IX_Activities_VisitCoordinates",
                schema: "dictatia",
                table: "Activities",
                columns: new[] { "StartsAtUtc", "Latitude", "Longitude" },
                filter: "\"Type\" = 'VISIT' AND \"Latitude\" IS NOT NULL AND \"Longitude\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Activities_CoordinatesPair",
                schema: "dictatia",
                table: "Activities",
                sql: "((\"Latitude\" IS NULL AND \"Longitude\" IS NULL) OR (\"Latitude\" IS NOT NULL AND \"Longitude\" IS NOT NULL AND \"Latitude\" BETWEEN -90 AND 90 AND \"Longitude\" BETWEEN -180 AND 180))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_CustomerAddresses_Coordinates",
                schema: "dictatia",
                table: "CustomerAddresses");

            migrationBuilder.DropCheckConstraint(
                name: "CK_CustomerAddresses_CoordinatesPair",
                schema: "dictatia",
                table: "CustomerAddresses");

            migrationBuilder.DropIndex(
                name: "IX_Activities_VisitCoordinates",
                schema: "dictatia",
                table: "Activities");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Activities_CoordinatesPair",
                schema: "dictatia",
                table: "Activities");

            migrationBuilder.DropColumn(
                name: "Latitude",
                schema: "dictatia",
                table: "CustomerAddresses");

            migrationBuilder.DropColumn(
                name: "Longitude",
                schema: "dictatia",
                table: "CustomerAddresses");

            migrationBuilder.DropColumn(
                name: "Latitude",
                schema: "dictatia",
                table: "Activities");

            migrationBuilder.DropColumn(
                name: "Longitude",
                schema: "dictatia",
                table: "Activities");
        }
    }
}
