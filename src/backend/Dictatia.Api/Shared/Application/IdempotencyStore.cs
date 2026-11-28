using Dictatia.Api.Identity.Infrastructure;
using Dictatia.Api.Shared.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Dictatia.Api.Shared.Application;

public sealed record StoredIdempotencyOperation(
    Guid Id, string RequestFingerprint, Guid? CustomerId, Guid? AddressId, DateTime ExpiresAtUtc);

/// <summary>Stages legacy operation records in the caller's scoped context and transaction.</summary>
public sealed class IdempotencyStore(DictatiaDbContext db)
{
    public async Task<StoredIdempotencyOperation?> FindAsync(
        string actorKind, Guid actorId, string operation, Guid? targetId, string key, CancellationToken cancellationToken)
    {
        var row = await db.CustomerCreationOperations.SingleOrDefaultAsync(item =>
            item.ActorKind == actorKind && item.ActorId == actorId && item.Operation == operation &&
            item.TargetCustomerId == targetId && item.IdempotencyKey == key, cancellationToken);
        return row is null ? null : new(row.Id, row.RequestFingerprint, row.CustomerId, row.AddressId, row.ExpiresAtUtc);
    }

    public void Remove(StoredIdempotencyOperation operation) =>
        db.CustomerCreationOperations.Remove(db.CustomerCreationOperations.Local.Single(item => item.Id == operation.Id));

    public void Record(string actorKind, Guid actorId, string operation, string key, string fingerprint,
        Guid? customerId, Guid? targetCustomerId, Guid? addressId, DateTime nowUtc) =>
        db.CustomerCreationOperations.Add(new CustomerCreationOperation(
            actorKind, actorId, operation, key, fingerprint, customerId, targetCustomerId, addressId, nowUtc));

    public Task<int> DeleteExpiredBatchAsync(int limit, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH expired AS (
                SELECT "Id"
                FROM "dictatia"."CustomerCreationOperations"
                WHERE "ExpiresAtUtc" < CURRENT_TIMESTAMP
                ORDER BY "ExpiresAtUtc", "Id"
                LIMIT {limit}
                FOR UPDATE SKIP LOCKED
            )
            DELETE FROM "dictatia"."CustomerCreationOperations" operation
            USING expired
            WHERE operation."Id" = expired."Id";
            """, cancellationToken);
}
