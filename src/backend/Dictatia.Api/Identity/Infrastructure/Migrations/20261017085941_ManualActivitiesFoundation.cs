using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dictatia.Api.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ManualActivitiesFoundation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Activities",
                schema: "dictatia",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    StartsAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EndsAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Notes = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: true),
                    Summary = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Location = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ResponsibleUserId = table.Column<Guid>(type: "uuid", nullable: true),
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
                    table.PrimaryKey("PK_Activities", x => x.Id);
                    table.CheckConstraint("CK_Activities_CreatedActor", "((\"CreatedByUserId\" IS NOT NULL AND \"CreatedByIntegrationId\" IS NULL) OR (\"CreatedByUserId\" IS NULL AND \"CreatedByIntegrationId\" IS NOT NULL))");
                    table.CheckConstraint("CK_Activities_EndsAtAfterStart", "\"EndsAtUtc\" IS NULL OR \"EndsAtUtc\" >= \"StartsAtUtc\"");
                    table.CheckConstraint("CK_Activities_Status", "\"Status\" IN ('PLANNED', 'COMPLETED', 'CANCELLED')");
                    table.CheckConstraint("CK_Activities_Type", "\"Type\" IN ('VISIT', 'CALL')");
                    table.CheckConstraint("CK_Activities_UpdatedActor", "((\"UpdatedByUserId\" IS NOT NULL AND \"UpdatedByIntegrationId\" IS NULL) OR (\"UpdatedByUserId\" IS NULL AND \"UpdatedByIntegrationId\" IS NOT NULL))");
                    table.ForeignKey(
                        name: "FK_Activities_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalSchema: "dictatia",
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Activities_Integrations_CreatedByIntegrationId",
                        column: x => x.CreatedByIntegrationId,
                        principalSchema: "dictatia",
                        principalTable: "Integrations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Activities_Integrations_UpdatedByIntegrationId",
                        column: x => x.UpdatedByIntegrationId,
                        principalSchema: "dictatia",
                        principalTable: "Integrations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Activities_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalSchema: "dictatia",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Activities_Users_ResponsibleUserId",
                        column: x => x.ResponsibleUserId,
                        principalSchema: "dictatia",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Activities_Users_UpdatedByUserId",
                        column: x => x.UpdatedByUserId,
                        principalSchema: "dictatia",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_Activities_Id_CustomerId",
                schema: "dictatia",
                table: "Activities",
                columns: new[] { "Id", "CustomerId" });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_Contacts_Id_CustomerId",
                schema: "dictatia",
                table: "Contacts",
                columns: new[] { "Id", "CustomerId" });

            migrationBuilder.CreateTable(
                name: "ActivityContacts",
                schema: "dictatia",
                columns: table => new
                {
                    ActivityId = table.Column<Guid>(type: "uuid", nullable: false),
                    ContactId = table.Column<Guid>(type: "uuid", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ActivityContacts", x => new { x.ActivityId, x.ContactId });
                    table.ForeignKey(
                        name: "FK_ActivityContacts_Activities_ActivityId_CustomerId",
                        columns: x => new { x.ActivityId, x.CustomerId },
                        principalSchema: "dictatia",
                        principalTable: "Activities",
                        principalColumns: new[] { "Id", "CustomerId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ActivityContacts_Contacts_ContactId_CustomerId",
                        columns: x => new { x.ContactId, x.CustomerId },
                        principalSchema: "dictatia",
                        principalTable: "Contacts",
                        principalColumns: new[] { "Id", "CustomerId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Activities_CreatedByIntegrationId",
                schema: "dictatia",
                table: "Activities",
                column: "CreatedByIntegrationId");

            migrationBuilder.CreateIndex(
                name: "IX_Activities_CreatedByUserId",
                schema: "dictatia",
                table: "Activities",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Activities_CustomerTimeline",
                schema: "dictatia",
                table: "Activities",
                columns: new[] { "CustomerId", "StartsAtUtc", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_Activities_ResponsibleUserId",
                schema: "dictatia",
                table: "Activities",
                column: "ResponsibleUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Activities_StartsAtUtc",
                schema: "dictatia",
                table: "Activities",
                column: "StartsAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_Activities_Status",
                schema: "dictatia",
                table: "Activities",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_Activities_UpdatedByIntegrationId",
                schema: "dictatia",
                table: "Activities",
                column: "UpdatedByIntegrationId");

            migrationBuilder.CreateIndex(
                name: "IX_Activities_UpdatedByUserId",
                schema: "dictatia",
                table: "Activities",
                column: "UpdatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_ActivityContacts_ContactId",
                schema: "dictatia",
                table: "ActivityContacts",
                column: "ContactId");

            migrationBuilder.CreateIndex(
                name: "IX_ActivityContacts_ActivityId_CustomerId",
                schema: "dictatia",
                table: "ActivityContacts",
                columns: new[] { "ActivityId", "CustomerId" });

            migrationBuilder.CreateIndex(
                name: "IX_ActivityContacts_ContactId_CustomerId",
                schema: "dictatia",
                table: "ActivityContacts",
                columns: new[] { "ContactId", "CustomerId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ActivityContacts",
                schema: "dictatia");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_Contacts_Id_CustomerId",
                schema: "dictatia",
                table: "Contacts");

            migrationBuilder.DropTable(
                name: "Activities",
                schema: "dictatia");
        }
    }
}
