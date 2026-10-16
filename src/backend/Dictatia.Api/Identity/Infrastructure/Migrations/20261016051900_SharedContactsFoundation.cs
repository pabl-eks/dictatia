using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dictatia.Api.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SharedContactsFoundation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Contacts",
                schema: "dictatia",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    Role = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                    Phone = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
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
                    table.PrimaryKey("PK_Contacts", x => x.Id);
                    table.CheckConstraint("CK_Contacts_CreatedActor", "((\"CreatedByUserId\" IS NOT NULL AND \"CreatedByIntegrationId\" IS NULL) OR (\"CreatedByUserId\" IS NULL AND \"CreatedByIntegrationId\" IS NOT NULL))");
                    table.CheckConstraint("CK_Contacts_UpdatedActor", "((\"UpdatedByUserId\" IS NOT NULL AND \"UpdatedByIntegrationId\" IS NULL) OR (\"UpdatedByUserId\" IS NULL AND \"UpdatedByIntegrationId\" IS NOT NULL))");
                    table.ForeignKey(
                        name: "FK_Contacts_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalSchema: "dictatia",
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Contacts_Integrations_CreatedByIntegrationId",
                        column: x => x.CreatedByIntegrationId,
                        principalSchema: "dictatia",
                        principalTable: "Integrations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Contacts_Integrations_UpdatedByIntegrationId",
                        column: x => x.UpdatedByIntegrationId,
                        principalSchema: "dictatia",
                        principalTable: "Integrations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Contacts_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalSchema: "dictatia",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Contacts_Users_UpdatedByUserId",
                        column: x => x.UpdatedByUserId,
                        principalSchema: "dictatia",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Contacts_CreatedByIntegrationId",
                schema: "dictatia",
                table: "Contacts",
                column: "CreatedByIntegrationId");

            migrationBuilder.CreateIndex(
                name: "IX_Contacts_CreatedByUserId",
                schema: "dictatia",
                table: "Contacts",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Contacts_CustomerId",
                schema: "dictatia",
                table: "Contacts",
                column: "CustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_Contacts_CustomerNameId",
                schema: "dictatia",
                table: "Contacts",
                columns: new[] { "CustomerId", "Name", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_Contacts_UpdatedByIntegrationId",
                schema: "dictatia",
                table: "Contacts",
                column: "UpdatedByIntegrationId");

            migrationBuilder.CreateIndex(
                name: "IX_Contacts_UpdatedByUserId",
                schema: "dictatia",
                table: "Contacts",
                column: "UpdatedByUserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Contacts",
                schema: "dictatia");
        }
    }
}
