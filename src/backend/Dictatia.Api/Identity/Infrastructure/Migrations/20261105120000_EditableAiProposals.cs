using Microsoft.EntityFrameworkCore.Migrations;

namespace Dictatia.Api.Identity.Infrastructure.Migrations;

public partial class EditableAiProposals : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "CreationOrigin", schema: "dictatia", table: "Activities",
            type: "character varying(40)", maxLength: 40, nullable: false, defaultValue: "STANDARD");
        migrationBuilder.AddColumn<string>(name: "CreationOrigin", schema: "dictatia", table: "Commitments",
            type: "character varying(40)", maxLength: 40, nullable: false, defaultValue: "STANDARD");
        migrationBuilder.AddColumn<DateTime>(name: "RecordedAtUtc", schema: "dictatia", table: "PrivateNoteAudioClips",
            type: "timestamp with time zone", nullable: true);

        migrationBuilder.AddCheckConstraint(name: "CK_Activities_CreationOrigin", schema: "dictatia", table: "Activities",
            sql: "\"CreationOrigin\" IN ('STANDARD', 'HUMAN_CONFIRMED_AI_PROPOSAL')");
        migrationBuilder.AddCheckConstraint(name: "CK_Commitments_CreationOrigin", schema: "dictatia", table: "Commitments",
            sql: "\"CreationOrigin\" IN ('STANDARD', 'HUMAN_CONFIRMED_AI_PROPOSAL')");

        migrationBuilder.CreateTable(
            name: "AIProposals",
            schema: "dictatia",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                OwnerUserId = table.Column<Guid>(type: "uuid", nullable: false),
                AiJobId = table.Column<Guid>(type: "uuid", nullable: false),
                ProposalSchemaVersion = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                ResultSchemaVersion = table.Column<int>(type: "integer", nullable: false),
                ExtractionSchemaVersion = table.Column<int>(type: "integer", nullable: false),
                SourceItemIdsJson = table.Column<string>(type: "jsonb", nullable: false),
                DraftJson = table.Column<string>(type: "jsonb", nullable: false),
                State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                CreationIdempotencyKey = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                CreationRequestFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                CreationIdempotencyExpiresAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                ConfirmationIdempotencyKey = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                ConfirmationRequestFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                ConfirmationReceiptJson = table.Column<string>(type: "jsonb", nullable: true),
                DiscardedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                ConfirmedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                ConfirmedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                ConcurrencyToken = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AIProposals", x => x.Id);
                table.CheckConstraint("CK_AIProposals_State", "\"State\" IN ('DRAFT', 'DISCARDED', 'CONFIRMED')");
                table.CheckConstraint("CK_AIProposals_SchemaVersions", "\"ProposalSchemaVersion\" = 1 AND \"ResultSchemaVersion\" IN (1, 2) AND \"ExtractionSchemaVersion\" IN (1, 2)");
                table.CheckConstraint("CK_AIProposals_CreationIdempotencyMetadata", "((\"CreationIdempotencyKey\" IS NULL AND \"CreationRequestFingerprint\" IS NULL AND \"CreationIdempotencyExpiresAtUtc\" IS NULL) OR (\"CreationIdempotencyKey\" IS NOT NULL AND \"CreationRequestFingerprint\" IS NOT NULL AND \"CreationIdempotencyExpiresAtUtc\" IS NOT NULL))");
                table.CheckConstraint("CK_AIProposals_ConfirmationMetadata", "((\"State\" = 'CONFIRMED' AND \"ConfirmationIdempotencyKey\" IS NOT NULL AND \"ConfirmationRequestFingerprint\" IS NOT NULL AND \"ConfirmationReceiptJson\" IS NOT NULL AND \"ConfirmedAtUtc\" IS NOT NULL AND \"ConfirmedByUserId\" IS NOT NULL) OR (\"State\" <> 'CONFIRMED' AND \"ConfirmationIdempotencyKey\" IS NULL AND \"ConfirmationRequestFingerprint\" IS NULL AND \"ConfirmationReceiptJson\" IS NULL AND \"ConfirmedAtUtc\" IS NULL AND \"ConfirmedByUserId\" IS NULL))");
                table.CheckConstraint("CK_AIProposals_DiscardedState", "((\"State\" = 'DISCARDED' AND \"DiscardedAtUtc\" IS NOT NULL) OR (\"State\" <> 'DISCARDED' AND \"DiscardedAtUtc\" IS NULL))");
                table.ForeignKey("FK_AIProposals_Users_OwnerUserId", x => x.OwnerUserId, "Users", "Id", principalSchema: "dictatia", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_AIProposals_AIJobs_AiJobId", x => x.AiJobId, "AIJobs", "Id", principalSchema: "dictatia", onDelete: ReferentialAction.Cascade);
                table.ForeignKey("FK_AIProposals_Users_ConfirmedByUserId", x => x.ConfirmedByUserId, "Users", "Id", principalSchema: "dictatia", onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateIndex(name: "UX_AIProposals_AiJobId", schema: "dictatia", table: "AIProposals", column: "AiJobId", unique: true);
        migrationBuilder.CreateIndex(name: "IX_AIProposals_ConfirmedByUserId", schema: "dictatia", table: "AIProposals", column: "ConfirmedByUserId");
        migrationBuilder.CreateIndex(name: "IX_AIProposals_OwnerStateUpdatedId", schema: "dictatia", table: "AIProposals",
            columns: new[] { "OwnerUserId", "State", "UpdatedAtUtc", "Id" });
        migrationBuilder.CreateIndex(name: "UX_AIProposals_OwnerCreateIdempotency", schema: "dictatia", table: "AIProposals",
            columns: new[] { "OwnerUserId", "CreationIdempotencyKey" }, unique: true, filter: "\"CreationIdempotencyKey\" IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "AIProposals", schema: "dictatia");
        migrationBuilder.DropCheckConstraint(name: "CK_Activities_CreationOrigin", schema: "dictatia", table: "Activities");
        migrationBuilder.DropCheckConstraint(name: "CK_Commitments_CreationOrigin", schema: "dictatia", table: "Commitments");
        migrationBuilder.DropColumn(name: "CreationOrigin", schema: "dictatia", table: "Activities");
        migrationBuilder.DropColumn(name: "CreationOrigin", schema: "dictatia", table: "Commitments");
        migrationBuilder.DropColumn(name: "RecordedAtUtc", schema: "dictatia", table: "PrivateNoteAudioClips");
    }
}
