using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dictatia.Api.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ActivityTypes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Activities_Type",
                schema: "dictatia",
                table: "Activities");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Activities_Type",
                schema: "dictatia",
                table: "Activities",
                sql: "\"Type\" IN ('VISIT', 'CALL', 'EMAIL', 'MEETING', 'MESSAGE')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Activities_Type",
                schema: "dictatia",
                table: "Activities");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Activities_Type",
                schema: "dictatia",
                table: "Activities",
                sql: "\"Type\" IN ('VISIT', 'CALL')");
        }
    }
}
