using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dictatia.Api.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CustomerCommercialGroupAssignment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CommercialGroupId",
                schema: "dictatia",
                table: "Customers",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Customers_CommercialGroupId",
                schema: "dictatia",
                table: "Customers",
                column: "CommercialGroupId");

            migrationBuilder.AddForeignKey(
                name: "FK_Customers_CommercialGroups_CommercialGroupId",
                schema: "dictatia",
                table: "Customers",
                column: "CommercialGroupId",
                principalSchema: "dictatia",
                principalTable: "CommercialGroups",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Customers_CommercialGroups_CommercialGroupId",
                schema: "dictatia",
                table: "Customers");

            migrationBuilder.DropIndex(
                name: "IX_Customers_CommercialGroupId",
                schema: "dictatia",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "CommercialGroupId",
                schema: "dictatia",
                table: "Customers");
        }
    }
}
