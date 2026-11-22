using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dictatia.Api.Identity.Infrastructure.Migrations;

partial class Mvp0151LanguagePreferences : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "PreferredLanguage",
            schema: "dictatia",
            table: "Users",
            type: "character varying(5)",
            maxLength: 5,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "PreferredLanguage",
            schema: "dictatia",
            table: "Invitations",
            type: "character varying(5)",
            maxLength: 5,
            nullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "CK_Users_PreferredLanguage",
            schema: "dictatia",
            table: "Users",
            sql: "\"PreferredLanguage\" IS NULL OR \"PreferredLanguage\" IN ('en', 'es-ES')");

        migrationBuilder.AddCheckConstraint(
            name: "CK_Invitations_PreferredLanguage",
            schema: "dictatia",
            table: "Invitations",
            sql: "\"PreferredLanguage\" IS NULL OR \"PreferredLanguage\" IN ('en', 'es-ES')");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_Users_PreferredLanguage",
            schema: "dictatia",
            table: "Users");

        migrationBuilder.DropCheckConstraint(
            name: "CK_Invitations_PreferredLanguage",
            schema: "dictatia",
            table: "Invitations");

        migrationBuilder.DropColumn(
            name: "PreferredLanguage",
            schema: "dictatia",
            table: "Users");

        migrationBuilder.DropColumn(
            name: "PreferredLanguage",
            schema: "dictatia",
            table: "Invitations");
    }
}
