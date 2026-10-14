using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dictatia.Api.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CustomerDeletionAuditAndIdempotencyCleanup : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CustomerDeletionAudits",
                schema: "dictatia",
                columns: table => new
                {
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    LegalName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    DeletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    DeletedByUserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustomerDeletionAudits", x => x.CustomerId);
                    table.ForeignKey(
                        name: "FK_CustomerDeletionAudits_Users_DeletedByUserId",
                        column: x => x.DeletedByUserId,
                        principalSchema: "dictatia",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CustomerCreationOperations_ExpiresAtUtc",
                schema: "dictatia",
                table: "CustomerCreationOperations",
                column: "ExpiresAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerDeletionAudits_DeletedByUserId",
                schema: "dictatia",
                table: "CustomerDeletionAudits",
                column: "DeletedByUserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CustomerDeletionAudits",
                schema: "dictatia");

            migrationBuilder.DropIndex(
                name: "IX_CustomerCreationOperations_ExpiresAtUtc",
                schema: "dictatia",
                table: "CustomerCreationOperations");
        }
    }
}
