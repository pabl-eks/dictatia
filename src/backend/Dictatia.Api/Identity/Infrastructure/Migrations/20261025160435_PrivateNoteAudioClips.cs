using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dictatia.Api.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PrivateNoteAudioClips : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AudioByteLength",
                schema: "dictatia",
                table: "PrivateNotes");

            migrationBuilder.DropColumn(
                name: "AudioContentType",
                schema: "dictatia",
                table: "PrivateNotes");

            migrationBuilder.DropColumn(
                name: "AudioDurationSeconds",
                schema: "dictatia",
                table: "PrivateNotes");

            migrationBuilder.DropColumn(
                name: "AudioStorageKey",
                schema: "dictatia",
                table: "PrivateNotes");

            migrationBuilder.CreateTable(
                name: "PrivateNoteAudioClips",
                schema: "dictatia",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PrivateNoteId = table.Column<Guid>(type: "uuid", nullable: false),
                    OriginalFileName = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    ContentType = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ByteLength = table.Column<long>(type: "bigint", nullable: false),
                    DurationSeconds = table.Column<double>(type: "double precision", nullable: false),
                    StorageKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PrivateNoteAudioClips", x => x.Id);
                    table.CheckConstraint("CK_PrivateNoteAudioClips_ByteLength_Positive", "\"ByteLength\" > 0");
                    table.CheckConstraint("CK_PrivateNoteAudioClips_Duration_NonNegative", "\"DurationSeconds\" >= 0");
                    table.ForeignKey(
                        name: "FK_PrivateNoteAudioClips_PrivateNotes_PrivateNoteId",
                        column: x => x.PrivateNoteId,
                        principalSchema: "dictatia",
                        principalTable: "PrivateNotes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PrivateNoteAudioClips_NoteCreatedId",
                schema: "dictatia",
                table: "PrivateNoteAudioClips",
                columns: new[] { "PrivateNoteId", "CreatedAtUtc", "Id" });

            migrationBuilder.CreateIndex(
                name: "UX_PrivateNoteAudioClips_StorageKey",
                schema: "dictatia",
                table: "PrivateNoteAudioClips",
                column: "StorageKey",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PrivateNoteAudioClips",
                schema: "dictatia");

            migrationBuilder.AddColumn<long>(
                name: "AudioByteLength",
                schema: "dictatia",
                table: "PrivateNotes",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AudioContentType",
                schema: "dictatia",
                table: "PrivateNotes",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "AudioDurationSeconds",
                schema: "dictatia",
                table: "PrivateNotes",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AudioStorageKey",
                schema: "dictatia",
                table: "PrivateNotes",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);
        }
    }
}
