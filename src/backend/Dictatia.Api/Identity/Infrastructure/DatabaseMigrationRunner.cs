using System.Data.Common;
using Microsoft.EntityFrameworkCore;

namespace Dictatia.Api.Identity.Infrastructure;

public sealed class DatabaseMigrationRunner(DictatiaDbContext db, ILogger<DatabaseMigrationRunner> logger)
{
    private const long MigrationLockKey = 5_831_722;

    public async Task ApplyAsync(CancellationToken cancellationToken, bool restrictHistoryAccess = false)
    {
        await using var connection = db.Database.GetDbConnection();
        await connection.OpenAsync(cancellationToken);
        await ExecuteCommandAsync(connection, "SELECT pg_advisory_lock(5831722)", cancellationToken);

        try
        {
            await db.Database.MigrateAsync(cancellationToken);
            if (restrictHistoryAccess)
                await ExecuteCommandAsync(connection, "REVOKE ALL ON TABLE dictatia.\"__EFMigrationsHistory\" FROM dictatia_app", cancellationToken);
            logger.LogInformation("Database migrations applied successfully");
        }
        finally
        {
            await ExecuteCommandAsync(connection, $"SELECT pg_advisory_unlock({MigrationLockKey})", cancellationToken);
        }
    }

    private static async Task ExecuteCommandAsync(DbConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
