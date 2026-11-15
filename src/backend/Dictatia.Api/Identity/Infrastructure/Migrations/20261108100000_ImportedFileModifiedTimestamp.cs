using Microsoft.EntityFrameworkCore.Migrations;

namespace Dictatia.Api.Identity.Infrastructure.Migrations;

public sealed partial class ImportedFileModifiedTimestamp : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<DateTime>(
            name: "ImportedFileModifiedAtUtc",
            schema: "dictatia",
            table: "PrivateNoteAudioClips",
            type: "timestamp with time zone",
            nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(
            name: "ImportedFileModifiedAtUtc",
            schema: "dictatia",
            table: "PrivateNoteAudioClips");
}
