using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dictatia.Api.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CommitmentsFoundation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Commitments",
                schema: "dictatia",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    Category = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    AssignedUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    DueDate = table.Column<DateOnly>(type: "date", nullable: true),
                    ActivityId = table.Column<Guid>(type: "uuid", nullable: true),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: true),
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
                    table.PrimaryKey("PK_Commitments", x => x.Id);
                    table.CheckConstraint("CK_Commitments_Category", "\"Category\" IN ('TASK', 'FOLLOW_UP', 'DELIVERABLE', 'OTHER')");
                    table.CheckConstraint("CK_Commitments_CreatedActor", "((\"CreatedByUserId\" IS NOT NULL AND \"CreatedByIntegrationId\" IS NULL) OR (\"CreatedByUserId\" IS NULL AND \"CreatedByIntegrationId\" IS NOT NULL))");
                    table.CheckConstraint("CK_Commitments_Status", "\"Status\" IN ('OPEN', 'COMPLETED', 'CANCELLED')");
                    table.CheckConstraint("CK_Commitments_UpdatedActor", "((\"UpdatedByUserId\" IS NOT NULL AND \"UpdatedByIntegrationId\" IS NULL) OR (\"UpdatedByUserId\" IS NULL AND \"UpdatedByIntegrationId\" IS NOT NULL))");
                    table.ForeignKey(
                        name: "FK_Commitments_Activities_ActivityId",
                        column: x => x.ActivityId,
                        principalSchema: "dictatia",
                        principalTable: "Activities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Commitments_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalSchema: "dictatia",
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Commitments_Integrations_CreatedByIntegrationId",
                        column: x => x.CreatedByIntegrationId,
                        principalSchema: "dictatia",
                        principalTable: "Integrations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Commitments_Integrations_UpdatedByIntegrationId",
                        column: x => x.UpdatedByIntegrationId,
                        principalSchema: "dictatia",
                        principalTable: "Integrations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Commitments_Users_AssignedUserId",
                        column: x => x.AssignedUserId,
                        principalSchema: "dictatia",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Commitments_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalSchema: "dictatia",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Commitments_Users_UpdatedByUserId",
                        column: x => x.UpdatedByUserId,
                        principalSchema: "dictatia",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Commitments_ActivityDueDateId",
                schema: "dictatia",
                table: "Commitments",
                columns: new[] { "ActivityId", "DueDate", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_Commitments_AssignedUserId",
                schema: "dictatia",
                table: "Commitments",
                column: "AssignedUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Commitments_Category",
                schema: "dictatia",
                table: "Commitments",
                column: "Category");

            migrationBuilder.CreateIndex(
                name: "IX_Commitments_CreatedByIntegrationId",
                schema: "dictatia",
                table: "Commitments",
                column: "CreatedByIntegrationId");

            migrationBuilder.CreateIndex(
                name: "IX_Commitments_CreatedByUserId",
                schema: "dictatia",
                table: "Commitments",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Commitments_CustomerDueDateId",
                schema: "dictatia",
                table: "Commitments",
                columns: new[] { "CustomerId", "DueDate", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_Commitments_DueDate",
                schema: "dictatia",
                table: "Commitments",
                column: "DueDate");

            migrationBuilder.CreateIndex(
                name: "IX_Commitments_Status",
                schema: "dictatia",
                table: "Commitments",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_Commitments_UpdatedByIntegrationId",
                schema: "dictatia",
                table: "Commitments",
                column: "UpdatedByIntegrationId");

            migrationBuilder.CreateIndex(
                name: "IX_Commitments_UpdatedByUserId",
                schema: "dictatia",
                table: "Commitments",
                column: "UpdatedByUserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Commitments",
                schema: "dictatia");
        }
    }
}
