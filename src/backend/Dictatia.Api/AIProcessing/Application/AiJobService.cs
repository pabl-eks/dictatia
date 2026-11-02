using System.Security.Cryptography;
using System.Text;
using Dictatia.Api.AIProcessing.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Dictatia.Api.Recordings.Application;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Dictatia.Api.AIProcessing.Application;

public sealed record AiJobListQuery(int Page, int PageSize);
public sealed record AiJobListResult(IReadOnlyList<AiJob> Items, int Page, int PageSize, int Total);
public sealed record AiJobCreateResult(AiJob? Job, bool Replayed, string? ConflictCode)
{
    public static AiJobCreateResult Success(AiJob job, bool replayed) => new(job, replayed, null);
    public static AiJobCreateResult Conflict(string code) => new(null, false, code);
}

public sealed class AiJobService(
    DictatiaDbContext db,
    IPrivateNoteJobSource privateNoteJobSource,
    TimeProvider timeProvider)
{
    public async Task<AiJobCreateResult> CreateAsync(
        Guid ownerUserId,
        Guid privateNoteId,
        IReadOnlyCollection<Guid> selectedClipIds,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var requestedClipIds = selectedClipIds.ToArray();
        if (requestedClipIds.Length is < 1 or > 12 ||
            requestedClipIds.Any(clipId => clipId == Guid.Empty) ||
            requestedClipIds.Distinct().Count() != requestedClipIds.Length)
            return AiJobCreateResult.Conflict("invalid_source_selection");

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var requestFingerprint = Fingerprint(privateNoteId, requestedClipIds);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var existing = await FindByIdempotencyKeyAsync(ownerUserId, idempotencyKey, cancellationToken);
            if (existing is not null && existing.CreationIdempotencyExpiresAtUtc > now)
                return ReplayOrConflict(existing, requestFingerprint);
            if (existing?.ReleaseExpiredIdempotencyKey(now) == true)
                await db.SaveChangesAsync(cancellationToken);

            var source = await privateNoteJobSource.ResolveJobSourceAsync(
                ownerUserId, privateNoteId, requestedClipIds, cancellationToken);
            if (source is null) return AiJobCreateResult.Conflict("not_found");

            // The note lock serializes same-source creations and clip edits.
            // Re-read after acquiring it so a concurrent identical request
            // returns the row committed by the request that won the lock.
            existing = await FindByIdempotencyKeyAsync(ownerUserId, idempotencyKey, cancellationToken);
            if (existing is not null && existing.CreationIdempotencyExpiresAtUtc > now)
                return ReplayOrConflict(existing, requestFingerprint);
            if (existing?.ReleaseExpiredIdempotencyKey(now) == true)
                await db.SaveChangesAsync(cancellationToken);

            var sourceFingerprint = AiJobSourceFingerprint.ToCanonicalHex(
                Fingerprint(source.PrivateNoteId, source.OrderedClipIds));
            var job = new AiJob(
                ownerUserId,
                source.PrivateNoteId,
                source.OrderedClipIds,
                sourceFingerprint,
                idempotencyKey,
                requestFingerprint,
                now);
            db.AiJobs.Add(job);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return AiJobCreateResult.Success(job, false);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            await transaction.RollbackAsync(cancellationToken);
            var concurrent = await db.AiJobs.AsNoTracking().SingleOrDefaultAsync(
                job => job.OwnerUserId == ownerUserId && job.CreationIdempotencyKey == idempotencyKey,
                cancellationToken);
            if (concurrent is not null && concurrent.CreationIdempotencyExpiresAtUtc > timeProvider.GetUtcNow().UtcDateTime)
                return ReplayOrConflict(concurrent, requestFingerprint);
            return AiJobCreateResult.Conflict("idempotency_conflict");
        }
    }

    public Task<AiJob?> GetAsync(Guid ownerUserId, Guid jobId, CancellationToken cancellationToken) =>
        db.AiJobs.AsNoTracking().SingleOrDefaultAsync(
            job => job.OwnerUserId == ownerUserId && job.Id == jobId,
            cancellationToken);

    public async Task<AiJobListResult> ListAsync(Guid ownerUserId, AiJobListQuery query, CancellationToken cancellationToken)
    {
        var ownerJobs = db.AiJobs.AsNoTracking().Where(job => job.OwnerUserId == ownerUserId);
        var total = await ownerJobs.CountAsync(cancellationToken);
        var items = await ownerJobs
            .OrderByDescending(job => job.CreatedAtUtc)
            .ThenByDescending(job => job.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(cancellationToken);
        return new AiJobListResult(items, query.Page, query.PageSize, total);
    }

    private Task<AiJob?> FindByIdempotencyKeyAsync(Guid ownerUserId, string idempotencyKey, CancellationToken cancellationToken) =>
        db.AiJobs.SingleOrDefaultAsync(
            job => job.OwnerUserId == ownerUserId && job.CreationIdempotencyKey == idempotencyKey,
            cancellationToken);

    private static AiJobCreateResult ReplayOrConflict(AiJob existing, string requestFingerprint) =>
        string.Equals(existing.CreationRequestFingerprint, requestFingerprint, StringComparison.Ordinal)
            ? AiJobCreateResult.Success(existing, true)
            : AiJobCreateResult.Conflict("idempotency_conflict");

    private static string Fingerprint(Guid privateNoteId, IEnumerable<Guid> clipIds)
    {
        var orderedPayload = $"{privateNoteId:N}|{string.Join('|', clipIds.Select(clipId => clipId.ToString("N")))}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(orderedPayload)));
    }
}
