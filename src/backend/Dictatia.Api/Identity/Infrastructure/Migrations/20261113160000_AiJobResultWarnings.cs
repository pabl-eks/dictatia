using Dictatia.Api.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dictatia.Api.Identity.Infrastructure.Migrations;

public partial class AiJobResultWarnings : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_AIProposals_SchemaVersions",
            schema: "dictatia",
            table: "AIProposals");

        migrationBuilder.AddCheckConstraint(
            name: "CK_AIProposals_SchemaVersions",
            schema: "dictatia",
            table: "AIProposals",
            sql: "\"ProposalSchemaVersion\" IN (1, 2) AND \"ResultSchemaVersion\" IN (1, 2, 3) AND \"ExtractionSchemaVersion\" IN (1, 2, 3)");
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
            sql: "\"ProposalSchemaVersion\" IN (1, 2) AND \"ResultSchemaVersion\" IN (1, 2) AND \"ExtractionSchemaVersion\" IN (1, 2, 3)");
    }
}
