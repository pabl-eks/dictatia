using Microsoft.EntityFrameworkCore.Migrations;

namespace Dictatia.Api.Identity.Infrastructure.Migrations;

public sealed partial class AiProposalDraftSchemaV2 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<int>(
            name: "ProposalSchemaVersion",
            schema: "dictatia",
            table: "AIProposals",
            type: "integer",
            nullable: false,
            defaultValue: 2,
            oldClrType: typeof(int),
            oldType: "integer",
            oldDefaultValue: 1);

        migrationBuilder.DropCheckConstraint(
            name: "CK_AIProposals_SchemaVersions",
            schema: "dictatia",
            table: "AIProposals");

        migrationBuilder.AddCheckConstraint(
            name: "CK_AIProposals_SchemaVersions",
            schema: "dictatia",
            table: "AIProposals",
            sql: "\"ProposalSchemaVersion\" IN (1, 2) AND \"ResultSchemaVersion\" IN (1, 2) AND \"ExtractionSchemaVersion\" IN (1, 2, 3)");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_AIProposals_SchemaVersions",
            schema: "dictatia",
            table: "AIProposals");

        migrationBuilder.AddCheckConstraint(
            name: "CK_AIProposals_SchemaVersions",
            schema: "dictatia",
            table: "AIProposals",
            sql: "\"ProposalSchemaVersion\" = 1 AND \"ResultSchemaVersion\" IN (1, 2) AND \"ExtractionSchemaVersion\" IN (1, 2, 3)");

        migrationBuilder.AlterColumn<int>(
            name: "ProposalSchemaVersion",
            schema: "dictatia",
            table: "AIProposals",
            type: "integer",
            nullable: false,
            defaultValue: 1,
            oldClrType: typeof(int),
            oldType: "integer",
            oldDefaultValue: 2);
    }
}
