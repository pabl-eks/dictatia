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

        var migrationsAssembly = db.GetService<IMigrationsAssembly>();
        var migrationType = migrationsAssembly.Migrations[ProviderFailureCodesMigrationId];
        var migration = (Migration)Activator.CreateInstance(migrationType)!;
        var initializer = db.GetService<IModelRuntimeInitializer>();
        var snapshotModel = initializer.Initialize(migrationsAssembly.ModelSnapshot!.Model, designTime: true).GetRelationalModel();
        var migrationTargetModel = initializer.Initialize(migration.TargetModel, designTime: true).GetRelationalModel();
        var currentModel = db.GetService<IDesignTimeModel>().Model.GetRelationalModel();
        var differ = db.GetService<IMigrationsModelDiffer>();

        Assert.Empty(differ.GetDifferences(snapshotModel, migrationTargetModel));
        Assert.Empty(differ.GetDifferences(snapshotModel, currentModel));
        Assert.Contains(migrationTargetModel.Tables, table => table.Name == "AIJobs" && table.Schema == "dictatia");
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
}
