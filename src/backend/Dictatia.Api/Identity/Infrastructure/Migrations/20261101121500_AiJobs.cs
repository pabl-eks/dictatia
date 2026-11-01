using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dictatia.Api.Identity.Infrastructure.Migrations;

public partial class AiJobs : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AIJobs",
            schema: "dictatia",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                OwnerUserId = table.Column<Guid>(type: "uuid", nullable: false),
                PrivateNoteId = table.Column<Guid>(type: "uuid", nullable: false),
                SourceClipIds = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                SourceFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                CreationIdempotencyKey = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                CreationRequestFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                CreationIdempotencyExpiresAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AIJobs", job => job.Id);
                table.CheckConstraint("CK_AIJobs_Status", "\"Status\" IN ('PENDING', 'PROCESSING', 'COMPLETED', 'FAILED')");
                table.CheckConstraint("CK_AIJobs_SourceClipIds_Count", "cardinality(\"SourceClipIds\") BETWEEN 1 AND 12");
                table.CheckConstraint("CK_AIJobs_IdempotencyMetadata", "((\"CreationIdempotencyKey\" IS NULL AND \"CreationRequestFingerprint\" IS NULL AND \"CreationIdempotencyExpiresAtUtc\" IS NULL) OR (\"CreationIdempotencyKey\" IS NOT NULL AND \"CreationRequestFingerprint\" IS NOT NULL AND \"CreationIdempotencyExpiresAtUtc\" IS NOT NULL))");
                table.ForeignKey(
                    name: "FK_AIJobs_PrivateNotes_PrivateNoteId",
                    column: job => job.PrivateNoteId,
                    principalSchema: "dictatia",
                    principalTable: "PrivateNotes",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_AIJobs_Users_OwnerUserId",
                    column: job => job.OwnerUserId,
                    principalSchema: "dictatia",
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AIJobs_OwnerCreatedId",
            schema: "dictatia",
            table: "AIJobs",
            columns: new[] { "OwnerUserId", "CreatedAtUtc", "Id" });

        migrationBuilder.CreateIndex(
            name: "IX_AIJobs_PrivateNoteId",
            schema: "dictatia",
            table: "AIJobs",
            column: "PrivateNoteId");

        migrationBuilder.CreateIndex(
            name: "UX_AIJobs_OwnerCreationIdempotency",
            schema: "dictatia",
            table: "AIJobs",
            columns: new[] { "OwnerUserId", "CreationIdempotencyKey" },
            unique: true,
            filter: "\"CreationIdempotencyKey\" IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AIJobs",
            schema: "dictatia");
    }
}
