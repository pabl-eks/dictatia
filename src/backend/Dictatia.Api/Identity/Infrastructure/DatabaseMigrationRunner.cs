using System.Data.Common;
using Microsoft.EntityFrameworkCore;

namespace Dictatia.Api.Identity.Infrastructure;

public sealed class DatabaseMigrationRunner(DictatiaDbContext db, ILogger<DatabaseMigrationRunner> logger)
{
    private const long MigrationLockKey = 5_831_722;

    public async Task ApplyAsync(CancellationToken cancellationToken)
    {
        await using var connection = db.Database.GetDbConnection();
        await connection.OpenAsync(cancellationToken);
        await ExecuteLockCommandAsync(connection, "SELECT pg_advisory_lock(5831722)", cancellationToken);

        try
        {
            await db.Database.MigrateAsync(cancellationToken);
            logger.LogInformation("Database migrations applied successfully");
        }
        finally
        {
            await ExecuteLockCommandAsync(connection, $"SELECT pg_advisory_unlock({MigrationLockKey})", cancellationToken);
        }
    }

    private static async Task ExecuteLockCommandAsync(DbConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
