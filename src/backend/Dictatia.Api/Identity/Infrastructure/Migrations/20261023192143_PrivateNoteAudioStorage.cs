using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dictatia.Api.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PrivateNoteAudioStorage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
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

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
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
        }
    }
}
