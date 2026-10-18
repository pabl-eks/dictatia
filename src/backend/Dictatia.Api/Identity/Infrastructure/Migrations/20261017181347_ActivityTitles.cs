using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dictatia.Api.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ActivityTitles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Title",
                schema: "dictatia",
                table: "Activities",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            // Activities created before Title was introduced receive a stable,
            // human-readable value derived only from their existing type and
            // UTC start instant. No other column is changed.
            migrationBuilder.Sql("UPDATE \"dictatia\".\"Activities\" SET \"Title\" = TRIM(\"Type\") || ' — ' || to_char(\"StartsAtUtc\" AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI') || ' UTC' WHERE \"Title\" IS NULL OR btrim(\"Title\") = '';");

            migrationBuilder.AlterColumn<string>(
                name: "Title",
                schema: "dictatia",
                table: "Activities",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(200)",
                oldMaxLength: 200,
                oldNullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Title",
                schema: "dictatia",
                table: "Activities");
        }
    }
}
