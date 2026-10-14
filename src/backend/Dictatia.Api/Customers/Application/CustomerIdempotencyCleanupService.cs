using System.Data.Common;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Dictatia.Api.Customers.Application;

public sealed class CustomerIdempotencyCleanupService(
    IServiceScopeFactory scopeFactory,
    ILogger<CustomerIdempotencyCleanupService> logger) : BackgroundService
{
    private const long CleanupLockKey = 5_831_723;
    private const int BatchSize = 100;
    private static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await RunCleanupOnceAsync(stoppingToken);
        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await RunCleanupOnceAsync(stoppingToken);
        }
    }

    public async Task<int> RunCleanupOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            if (!await TryAcquireCleanupLockAsync(db, transaction, cancellationToken))
            {
                await transaction.CommitAsync(cancellationToken);
                return 0;
            }

            var deleted = await DeleteExpiredBatchAsync(db, transaction, "CustomerCreationOperations", cancellationToken);
            deleted += await DeleteExpiredBatchAsync(db, transaction, "CommercialGroupCreationOperations", cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            if (deleted > 0) logger.LogInformation("Removed {Count} expired customer and commercial-group idempotency records", deleted);
            return deleted;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Customer idempotency cleanup failed");
            return 0;
        }
    }

    private static async Task<bool> TryAcquireCleanupLockAsync(
        DictatiaDbContext db,
        IDbContextTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(db, transaction, "SELECT pg_try_advisory_xact_lock(5831723)");
        return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private static async Task<int> DeleteExpiredBatchAsync(
        DictatiaDbContext db,
        IDbContextTransaction transaction,
        string tableName,
        CancellationToken cancellationToken)
    {
        var table = tableName switch
        {
            "CustomerCreationOperations" => "CustomerCreationOperations",
            "CommercialGroupCreationOperations" => "CommercialGroupCreationOperations",
            _ => throw new ArgumentOutOfRangeException(nameof(tableName))
        };
        await using var command = CreateCommand(db, transaction, $"""
            WITH expired AS (
                SELECT "Id"
                FROM "dictatia"."{table}"
                WHERE "ExpiresAtUtc" < CURRENT_TIMESTAMP
                ORDER BY "ExpiresAtUtc", "Id"
                LIMIT {BatchSize}
                FOR UPDATE SKIP LOCKED
            )
            DELETE FROM "dictatia"."{table}" operation
            USING expired
            WHERE operation."Id" = expired."Id";
            """);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static DbCommand CreateCommand(DictatiaDbContext db, IDbContextTransaction transaction, string sql)
    {
        var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText = sql;
        return command;
    }
}
