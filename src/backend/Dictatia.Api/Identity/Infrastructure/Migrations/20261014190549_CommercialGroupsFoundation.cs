using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dictatia.Api.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CommercialGroupsFoundation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CommercialGroupCreationOperations",
                schema: "dictatia",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorKind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: false),
                    Operation = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    IdempotencyKey = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    RequestFingerprint = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    GroupId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CommercialGroupCreationOperations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CommercialGroups",
                schema: "dictatia",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    NormalizedName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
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
                    table.PrimaryKey("PK_CommercialGroups", x => x.Id);
                    table.CheckConstraint("CK_CommercialGroups_CreatedActor", "((\"CreatedByUserId\" IS NOT NULL AND \"CreatedByIntegrationId\" IS NULL) OR (\"CreatedByUserId\" IS NULL AND \"CreatedByIntegrationId\" IS NOT NULL))");
                    table.CheckConstraint("CK_CommercialGroups_UpdatedActor", "((\"UpdatedByUserId\" IS NOT NULL AND \"UpdatedByIntegrationId\" IS NULL) OR (\"UpdatedByUserId\" IS NULL AND \"UpdatedByIntegrationId\" IS NOT NULL))");
                    table.ForeignKey(
                        name: "FK_CommercialGroups_Integrations_CreatedByIntegrationId",
                        column: x => x.CreatedByIntegrationId,
                        principalSchema: "dictatia",
                        principalTable: "Integrations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CommercialGroups_Integrations_UpdatedByIntegrationId",
                        column: x => x.UpdatedByIntegrationId,
                        principalSchema: "dictatia",
                        principalTable: "Integrations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CommercialGroups_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalSchema: "dictatia",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CommercialGroups_Users_UpdatedByUserId",
                        column: x => x.UpdatedByUserId,
                        principalSchema: "dictatia",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CommercialGroupCreationOperations_ExpiresAtUtc",
                schema: "dictatia",
                table: "CommercialGroupCreationOperations",
                column: "ExpiresAtUtc");

            migrationBuilder.CreateIndex(
                name: "UX_CommercialGroupCreationOperations_Scope",
                schema: "dictatia",
                table: "CommercialGroupCreationOperations",
                columns: new[] { "ActorKind", "ActorId", "Operation", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CommercialGroups_CreatedByIntegrationId",
                schema: "dictatia",
                table: "CommercialGroups",
                column: "CreatedByIntegrationId");

            migrationBuilder.CreateIndex(
                name: "IX_CommercialGroups_CreatedByUserId",
                schema: "dictatia",
                table: "CommercialGroups",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_CommercialGroups_UpdatedByIntegrationId",
                schema: "dictatia",
                table: "CommercialGroups",
                column: "UpdatedByIntegrationId");

            migrationBuilder.CreateIndex(
                name: "IX_CommercialGroups_UpdatedByUserId",
                schema: "dictatia",
                table: "CommercialGroups",
                column: "UpdatedByUserId");

            migrationBuilder.CreateIndex(
                name: "UX_CommercialGroups_NormalizedName",
                schema: "dictatia",
                table: "CommercialGroups",
                column: "NormalizedName",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CommercialGroupCreationOperations",
                schema: "dictatia");

            migrationBuilder.DropTable(
                name: "CommercialGroups",
                schema: "dictatia");
        }
    }
}
