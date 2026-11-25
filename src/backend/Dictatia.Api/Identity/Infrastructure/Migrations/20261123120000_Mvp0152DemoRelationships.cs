using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dictatia.Api.Identity.Infrastructure.Migrations;

partial class Mvp0152DemoRelationships : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_DemoDataSeedRecords_Version",
            schema: "dictatia",
            table: "DemoDataSeedRecords");

        migrationBuilder.AddCheckConstraint(
            name: "CK_DemoDataSeedRecords_Version",
            schema: "dictatia",
            table: "DemoDataSeedRecords",
            sql: "\"Version\" IN ('demo-v1', 'demo-v2')");

        migrationBuilder.AddColumn<int>(
            name: "GroupCount",
            schema: "dictatia",
            table: "DemoDataSeedRecords",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "ContactCount",
            schema: "dictatia",
            table: "DemoDataSeedRecords",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "CommitmentCount",
            schema: "dictatia",
            table: "DemoDataSeedRecords",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddCheckConstraint(
            name: "CK_DemoDataSeedRecords_Counts",
            schema: "dictatia",
            table: "DemoDataSeedRecords",
            sql: "\"GroupCount\" >= 0 AND \"CustomerCount\" >= 0 AND \"ContactCount\" >= 0 AND \"ActivityCount\" >= 0 AND \"CommitmentCount\" >= 0");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM dictatia."DemoDataSeedRecords" WHERE "Version" = 'demo-v2') THEN
                    RAISE EXCEPTION 'Cannot roll back demo-v2 metadata while its seed marker exists.';
                END IF;
            END
            $$;
            """);

        migrationBuilder.DropCheckConstraint(
            name: "CK_DemoDataSeedRecords_Counts",
            schema: "dictatia",
            table: "DemoDataSeedRecords");

        migrationBuilder.DropCheckConstraint(
            name: "CK_DemoDataSeedRecords_Version",
            schema: "dictatia",
            table: "DemoDataSeedRecords");

        migrationBuilder.AddCheckConstraint(
            name: "CK_DemoDataSeedRecords_Version",
            schema: "dictatia",
            table: "DemoDataSeedRecords",
            sql: "\"Version\" = 'demo-v1'");

        migrationBuilder.DropColumn(name: "GroupCount", schema: "dictatia", table: "DemoDataSeedRecords");
        migrationBuilder.DropColumn(name: "ContactCount", schema: "dictatia", table: "DemoDataSeedRecords");
        migrationBuilder.DropColumn(name: "CommitmentCount", schema: "dictatia", table: "DemoDataSeedRecords");
    }
}
