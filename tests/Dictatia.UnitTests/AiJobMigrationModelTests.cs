using Dictatia.Api.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class AiJobMigrationModelTests
{
    private const string AiJobsMigrationId = "20261101121500_AiJobs";
    private const string WorkerMigrationId = "20261101205213_AiJobWorkerAndResult";
    private const string RetryMigrationId = "20261102155000_AiJobRetriesAndExecutionTracking";
    private const string ProviderFailureCodesMigrationId = "20261103120000_AiJobProviderFailureCodes";
    private const string EditableAiProposalsMigrationId = "20261105120000_EditableAiProposals";
    private const string ExtractionSchemaV3MigrationId = "20261107120000_ExtractionSchemaV3";
    private const string SourceDurationFailureCodeMigrationId = "20261107130000_AiJobSourceDurationFailureCode";
    private const string ImportedFileModifiedTimestampMigrationId = "20261108100000_ImportedFileModifiedTimestamp";
    private const string AiProposalDraftSchemaV2MigrationId = "20261108110000_AiProposalDraftSchemaV2";
    private const string AiJobResultWarningsMigrationId = "20261113160000_AiJobResultWarnings";
    private const string MapCoordinatesMigrationId = "20261118095537_Mvp014LocationCoordinates";
    private const string LanguagePreferencesMigrationId = "20261121160000_Mvp0151LanguagePreferences";
    private const string DemoDataMigrationId = "20261122120000_Mvp0152DemoData";
    private const string DemoRelationshipsMigrationId = "20261123120000_Mvp0152DemoRelationships";

    [Fact]
    public void Migration_is_discovered_and_its_target_matches_the_snapshot_and_current_model()
    {
        var options = new DbContextOptionsBuilder<DictatiaDbContext>()
            .UseNpgsql(
                "Host=localhost;Database=none;Username=x;Password=x",
                postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "dictatia"))
            .Options;
        using var db = new DictatiaDbContext(options);

        Assert.Contains(AiJobsMigrationId, db.Database.GetMigrations());
        Assert.Contains(WorkerMigrationId, db.Database.GetMigrations());
        Assert.Contains(RetryMigrationId, db.Database.GetMigrations());
        Assert.Contains(ProviderFailureCodesMigrationId, db.Database.GetMigrations());
        Assert.Contains(EditableAiProposalsMigrationId, db.Database.GetMigrations());
        Assert.Contains(ExtractionSchemaV3MigrationId, db.Database.GetMigrations());
        Assert.Contains(SourceDurationFailureCodeMigrationId, db.Database.GetMigrations());
        Assert.Contains(ImportedFileModifiedTimestampMigrationId, db.Database.GetMigrations());
        Assert.Contains(AiProposalDraftSchemaV2MigrationId, db.Database.GetMigrations());
        Assert.Contains(AiJobResultWarningsMigrationId, db.Database.GetMigrations());
        Assert.Contains(MapCoordinatesMigrationId, db.Database.GetMigrations());
        Assert.Contains(LanguagePreferencesMigrationId, db.Database.GetMigrations());
        Assert.Contains(DemoDataMigrationId, db.Database.GetMigrations());
        Assert.Contains(DemoRelationshipsMigrationId, db.Database.GetMigrations());

        var migrationsAssembly = db.GetService<IMigrationsAssembly>();
        var migrationType = migrationsAssembly.Migrations[DemoRelationshipsMigrationId];
        var migration = (Migration)Activator.CreateInstance(migrationType)!;
        var initializer = db.GetService<IModelRuntimeInitializer>();
        var snapshotModel = initializer.Initialize(migrationsAssembly.ModelSnapshot!.Model, designTime: true).GetRelationalModel();
        var migrationTargetModel = initializer.Initialize(migration.TargetModel, designTime: true).GetRelationalModel();
        var currentModel = db.GetService<IDesignTimeModel>().Model.GetRelationalModel();
        var differ = db.GetService<IMigrationsModelDiffer>();

        var snapshotToMigrationDifferences = differ.GetDifferences(snapshotModel, migrationTargetModel);
        Assert.True(snapshotToMigrationDifferences.Count == 0,
            $"The migration target model must match the snapshot. Differences: {string.Join(", ", snapshotToMigrationDifferences.Select(operation => operation.GetType().Name))}");
        var snapshotToCurrentDifferences = differ.GetDifferences(snapshotModel, currentModel);
        Assert.True(snapshotToCurrentDifferences.Count == 0,
            $"The current model must match the snapshot. Differences: {string.Join(", ", snapshotToCurrentDifferences.Select(operation => operation.GetType().Name))}");
        Assert.Contains(migrationTargetModel.Tables, table => table.Name == "AIProposals" && table.Schema == "dictatia");
        Assert.Contains(migrationTargetModel.Tables.Single(table => table.Name == "Activities" && table.Schema == "dictatia").Columns,
            column => column.Name == "CreationOrigin");
        Assert.Contains(migrationTargetModel.Tables.Single(table => table.Name == "Users" && table.Schema == "dictatia").Columns,
            column => column.Name == "PreferredLanguage");
        Assert.Contains(migrationTargetModel.Tables.Single(table => table.Name == "Invitations" && table.Schema == "dictatia").Columns,
            column => column.Name == "PreferredLanguage");
        Assert.Contains(migrationTargetModel.Tables.Single(table => table.Name == "Customers" && table.Schema == "dictatia").Columns,
            column => column.Name == "CreationOrigin");
        Assert.Contains(migrationTargetModel.Tables, table => table.Name == "DemoDataSeedRecords" && table.Schema == "dictatia");
        Assert.Contains(migrationTargetModel.Tables.Single(table => table.Name == "DemoDataSeedRecords" && table.Schema == "dictatia").Columns,
            column => column.Name == "GroupCount");
        Assert.Contains(migrationTargetModel.Tables.Single(table => table.Name == "DemoDataSeedRecords" && table.Schema == "dictatia").Columns,
            column => column.Name == "ContactCount");
        Assert.Contains(migrationTargetModel.Tables.Single(table => table.Name == "DemoDataSeedRecords" && table.Schema == "dictatia").Columns,
            column => column.Name == "CommitmentCount");
    }

    [Fact]
    public void Demo_relationships_migration_adds_counts_and_preserves_existing_seed_markers()
    {
        var options = new DbContextOptionsBuilder<DictatiaDbContext>()
            .UseNpgsql("Host=localhost;Database=none;Username=x;Password=x")
            .Options;
        using var db = new DictatiaDbContext(options);
        var migration = (Migration)Activator.CreateInstance(
            db.GetService<IMigrationsAssembly>().Migrations[DemoRelationshipsMigrationId])!;

        Assert.Equal(6, migration.UpOperations.Count);
        Assert.Single(migration.UpOperations.OfType<DropCheckConstraintOperation>(), operation =>
            operation.Name == "CK_DemoDataSeedRecords_Version" && operation.Table == "DemoDataSeedRecords");
        Assert.Single(migration.UpOperations.OfType<AddCheckConstraintOperation>(), operation =>
            operation.Name == "CK_DemoDataSeedRecords_Version" && operation.Sql.Contains("demo-v1", StringComparison.Ordinal) && operation.Sql.Contains("demo-v2", StringComparison.Ordinal));
        Assert.Equal(new[] { "GroupCount", "ContactCount", "CommitmentCount" },
            migration.UpOperations.OfType<AddColumnOperation>().Select(operation => operation.Name).ToArray());
        Assert.Single(migration.UpOperations.OfType<AddCheckConstraintOperation>(), operation =>
            operation.Name == "CK_DemoDataSeedRecords_Counts" && operation.Sql.Contains(">= 0", StringComparison.Ordinal));
        Assert.Contains(migration.DownOperations.OfType<SqlOperation>(), operation =>
            operation.Sql.Contains("Cannot roll back demo-v2 metadata", StringComparison.Ordinal));
    }

    [Fact]
    public void Imported_file_timestamp_migration_adds_only_a_nullable_column_without_backfill()
    {
        var options = new DbContextOptionsBuilder<DictatiaDbContext>()
            .UseNpgsql("Host=localhost;Database=none;Username=x;Password=x")
            .Options;
        using var db = new DictatiaDbContext(options);
        var migration = (Migration)Activator.CreateInstance(
            db.GetService<IMigrationsAssembly>().Migrations[ImportedFileModifiedTimestampMigrationId])!;

        var add = Assert.Single(migration.UpOperations.OfType<AddColumnOperation>());
        Assert.Equal("ImportedFileModifiedAtUtc", add.Name);
        Assert.Equal("PrivateNoteAudioClips", add.Table);
        Assert.Equal("dictatia", add.Schema);
        Assert.True(add.IsNullable);
        Assert.DoesNotContain(migration.UpOperations, operation => operation is UpdateDataOperation or AlterColumnOperation);
        var drop = Assert.Single(migration.DownOperations.OfType<DropColumnOperation>());
        Assert.Equal(add.Name, drop.Name);
    }

    [Fact]
    public void Proposal_schema_v2_migration_preserves_historical_versions_and_changes_only_the_default_and_constraint()
    {
        var options = new DbContextOptionsBuilder<DictatiaDbContext>()
            .UseNpgsql("Host=localhost;Database=none;Username=x;Password=x")
            .Options;
        using var db = new DictatiaDbContext(options);
        var migration = (Migration)Activator.CreateInstance(
            db.GetService<IMigrationsAssembly>().Migrations[AiProposalDraftSchemaV2MigrationId])!;

        var alter = Assert.Single(migration.UpOperations.OfType<AlterColumnOperation>());
        Assert.Equal("ProposalSchemaVersion", alter.Name);
        Assert.Equal(2, alter.DefaultValue);
        Assert.Equal(1, alter.OldColumn.DefaultValue);
        Assert.Single(migration.UpOperations.OfType<DropCheckConstraintOperation>(), operation => operation.Name == "CK_AIProposals_SchemaVersions");
        Assert.Single(migration.UpOperations.OfType<AddCheckConstraintOperation>(), operation =>
            operation.Name == "CK_AIProposals_SchemaVersions" && operation.Sql.Contains("IN (1, 2)", StringComparison.Ordinal));
        Assert.DoesNotContain(migration.UpOperations, operation => operation is UpdateDataOperation);
    }

    [Fact]
    public void Extraction_v3_migration_only_expands_the_proposal_extraction_version_constraint()
    {
        var options = new DbContextOptionsBuilder<DictatiaDbContext>()
            .UseNpgsql("Host=localhost;Database=none;Username=x;Password=x")
            .Options;
        using var db = new DictatiaDbContext(options);
        var migration = (Migration)Activator.CreateInstance(
            db.GetService<IMigrationsAssembly>().Migrations[ExtractionSchemaV3MigrationId])!;

        Assert.Equal(2, migration.UpOperations.Count);
        Assert.Single(migration.UpOperations.OfType<DropCheckConstraintOperation>(), operation =>
            operation.Name == "CK_AIProposals_SchemaVersions" && operation.Table == "AIProposals" && operation.Schema == "dictatia");
        Assert.Single(migration.UpOperations.OfType<AddCheckConstraintOperation>(), operation =>
            operation.Name == "CK_AIProposals_SchemaVersions" && operation.Table == "AIProposals" && operation.Schema == "dictatia" &&
            operation.Sql.Contains("IN (1, 2, 3)", StringComparison.Ordinal));
        Assert.Equal(2, migration.DownOperations.Count);
        Assert.Single(migration.DownOperations.OfType<AddCheckConstraintOperation>(), operation =>
            operation.Name == "CK_AIProposals_SchemaVersions" && operation.Sql.Contains("IN (1, 2)", StringComparison.Ordinal));
    }

    [Fact]
    public void Provider_failure_codes_migration_only_replaces_the_ai_jobs_failure_code_constraint()
    {
        var options = new DbContextOptionsBuilder<DictatiaDbContext>()
            .UseNpgsql("Host=localhost;Database=none;Username=x;Password=x")
            .Options;
        using var db = new DictatiaDbContext(options);
        var migrationType = db.GetService<IMigrationsAssembly>().Migrations[ProviderFailureCodesMigrationId];
        var migration = (Migration)Activator.CreateInstance(migrationType)!;

        Assert.Single(migration.UpOperations.OfType<DropCheckConstraintOperation>(), operation =>
            operation.Name == "CK_AIJobs_FailureCode" && operation.Table == "AIJobs" && operation.Schema == "dictatia");
        Assert.Single(migration.UpOperations.OfType<AddCheckConstraintOperation>(), operation =>
            operation.Name == "CK_AIJobs_FailureCode" && operation.Table == "AIJobs" && operation.Schema == "dictatia");
        Assert.Equal(2, migration.UpOperations.Count);
    }

    [Fact]
    public void Source_duration_failure_code_migration_only_expands_the_ai_job_failure_constraint()
    {
        var options = new DbContextOptionsBuilder<DictatiaDbContext>()
            .UseNpgsql("Host=localhost;Database=none;Username=x;Password=x")
            .Options;
        using var db = new DictatiaDbContext(options);
        var migration = (Migration)Activator.CreateInstance(
            db.GetService<IMigrationsAssembly>().Migrations[SourceDurationFailureCodeMigrationId])!;

        Assert.Equal(2, migration.UpOperations.Count);
        Assert.Single(migration.UpOperations.OfType<DropCheckConstraintOperation>(), operation =>
            operation.Name == "CK_AIJobs_FailureCode" && operation.Table == "AIJobs" && operation.Schema == "dictatia");
        Assert.Single(migration.UpOperations.OfType<AddCheckConstraintOperation>(), operation =>
            operation.Name == "CK_AIJobs_FailureCode" && operation.Table == "AIJobs" && operation.Schema == "dictatia" &&
            operation.Sql.Contains("ai_job_source_duration_exceeded", StringComparison.Ordinal));
    }

    [Fact]
    public void Retry_migration_only_adds_attempt_and_failure_metadata_to_ai_jobs()
    {
        var options = new DbContextOptionsBuilder<DictatiaDbContext>()
            .UseNpgsql("Host=localhost;Database=none;Username=x;Password=x")
            .Options;
        using var db = new DictatiaDbContext(options);
        var migrationType = db.GetService<IMigrationsAssembly>().Migrations[RetryMigrationId];
        var migration = (Migration)Activator.CreateInstance(migrationType)!;

        Assert.Equal(6, migration.UpOperations.Count(operation => operation is AddColumnOperation
        {
            Table: "AIJobs",
            Schema: "dictatia"
        }));
        Assert.Equal(4, migration.UpOperations.Count(operation => operation is AddCheckConstraintOperation
        {
            Table: "AIJobs",
            Schema: "dictatia"
        }));
        Assert.All(migration.UpOperations, operation =>
        {
            if (operation is AddColumnOperation addColumn)
            {
                Assert.Equal("AIJobs", addColumn.Table);
                Assert.Equal("dictatia", addColumn.Schema);
            }
            else if (operation is AddCheckConstraintOperation checkConstraint)
            {
                Assert.Equal("AIJobs", checkConstraint.Table);
                Assert.Equal("dictatia", checkConstraint.Schema);
            }
            else
            {
                Assert.Fail($"Unexpected migration operation {operation.GetType().Name}.");
            }
        });
    }

    [Fact]
    public void Worker_migration_only_adds_lease_and_result_columns_to_ai_jobs()
    {
        var options = new DbContextOptionsBuilder<DictatiaDbContext>()
            .UseNpgsql("Host=localhost;Database=none;Username=x;Password=x")
            .Options;
        using var db = new DictatiaDbContext(options);
        var migrationType = db.GetService<IMigrationsAssembly>().Migrations[WorkerMigrationId];
        var migration = (Migration)Activator.CreateInstance(migrationType)!;

        Assert.Equal(4, migration.UpOperations.Count(operation => operation is AddColumnOperation
        {
            Table: "AIJobs",
            Schema: "dictatia"
        }));
        Assert.Equal(2, migration.UpOperations.Count(operation => operation is AddCheckConstraintOperation
        {
            Table: "AIJobs",
            Schema: "dictatia"
        }));
        Assert.All(migration.UpOperations, operation =>
        {
            if (operation is AddColumnOperation addColumn)
            {
                Assert.Equal("AIJobs", addColumn.Table);
                Assert.Equal("dictatia", addColumn.Schema);
            }
            else if (operation is AddCheckConstraintOperation checkConstraint)
            {
                Assert.Equal("AIJobs", checkConstraint.Table);
                Assert.Equal("dictatia", checkConstraint.Schema);
            }
            else
            {
                Assert.Fail($"Unexpected migration operation {operation.GetType().Name}.");
            }
        });
    }

    [Fact]
    public void Migration_up_operations_only_create_the_ai_jobs_table_and_indexes()
    {
        var options = new DbContextOptionsBuilder<DictatiaDbContext>()
            .UseNpgsql("Host=localhost;Database=none;Username=x;Password=x")
            .Options;
        using var db = new DictatiaDbContext(options);
        var migrationType = db.GetService<IMigrationsAssembly>().Migrations[AiJobsMigrationId];
        var migration = (Migration)Activator.CreateInstance(migrationType)!;

        Assert.Contains(migration.UpOperations, operation => operation is CreateTableOperation
        {
            Name: "AIJobs",
            Schema: "dictatia"
        });
        Assert.Equal(3, migration.UpOperations.Count(operation => operation is CreateIndexOperation
        {
            Table: "AIJobs",
            Schema: "dictatia"
        }));
        Assert.All(migration.UpOperations, operation =>
        {
            if (operation is CreateTableOperation createTable)
            {
                Assert.Equal("AIJobs", createTable.Name);
                Assert.Equal("dictatia", createTable.Schema);
            }
            else if (operation is CreateIndexOperation createIndex)
            {
                Assert.Equal("AIJobs", createIndex.Table);
                Assert.Equal("dictatia", createIndex.Schema);
            }
            else
            {
                Assert.Fail($"Unexpected migration operation {operation.GetType().Name}.");
            }
        });
    }

    [Fact]
    public void Result_schema_v3_migration_only_allows_the_new_proposal_source_version()
    {
        var options = new DbContextOptionsBuilder<DictatiaDbContext>()
            .UseNpgsql("Host=localhost;Database=none;Username=x;Password=x")
            .Options;
        using var db = new DictatiaDbContext(options);
        var migration = (Migration)Activator.CreateInstance(
            db.GetService<IMigrationsAssembly>().Migrations[AiJobResultWarningsMigrationId])!;

        Assert.Single(migration.UpOperations.OfType<DropCheckConstraintOperation>(), operation =>
            operation.Name == "CK_AIProposals_SchemaVersions");
        Assert.Single(migration.UpOperations.OfType<AddCheckConstraintOperation>(), operation =>
            operation.Name == "CK_AIProposals_SchemaVersions" &&
            operation.Sql.Contains("\"ResultSchemaVersion\" IN (1, 2, 3)", StringComparison.Ordinal));
        Assert.DoesNotContain(migration.UpOperations, operation => operation is UpdateDataOperation or AlterColumnOperation);
        Assert.Single(migration.DownOperations.OfType<AddCheckConstraintOperation>(), operation =>
            operation.Name == "CK_AIProposals_SchemaVersions" &&
            operation.Sql.Contains("\"ResultSchemaVersion\" IN (1, 2)", StringComparison.Ordinal));
    }
}
