using System.Security.Cryptography;
using System.Text;
using Dictatia.Api.AIProcessing.Domain;
using Dictatia.Api.AIProcessing.Infrastructure;
using Dictatia.Api.Customers.Domain;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Infrastructure;
using Dictatia.Api.Recordings.Application;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Microsoft.Extensions.Options;

namespace Dictatia.Api.AIProcessing.Application;

public sealed record AiJobListQuery(int Page, int PageSize, Guid? PrivateNoteId = null);
public sealed record AiJobListResult(IReadOnlyList<AiJob> Items, int Page, int PageSize, int Total);
public sealed record AiJobCreateResult(AiJob? Job, bool Replayed, string? ConflictCode)
{
    public static AiJobCreateResult Success(AiJob job, bool replayed) => new(job, replayed, null);
    public static AiJobCreateResult Conflict(string code) => new(null, false, code);
}
public sealed record AiJobRetryResult(AiJob? Job, bool Replayed, string? ConflictCode)
{
    public static AiJobRetryResult Success(AiJob job, bool replayed) => new(job, replayed, null);
    public static AiJobRetryResult Conflict(string code) => new(null, false, code);
}

public sealed class AiJobService(
    DictatiaDbContext db,
    IPrivateNoteJobSource privateNoteJobSource,
    TimeProvider timeProvider,
    ActiveMembershipService memberships,
    AiJobResultValidator resultValidator,
    IOptions<AiJobResultLimitsOptions> resultLimits)
{
    private const string RetryOperation = "ai-job.retry";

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
            if (!IsSourceDurationWithinLimit(source.TotalDurationSeconds))
                return AiJobCreateResult.Conflict(AiJobFailureCodes.SourceDurationExceeded);

            // The note lock serializes same-source creations and clip edits.
            // Re-read after acquiring it so a concurrent identical request
            // returns the row committed by the request that won the lock.
            existing = await FindByIdempotencyKeyAsync(ownerUserId, idempotencyKey, cancellationToken);
            if (existing is not null && existing.CreationIdempotencyExpiresAtUtc > now)
                return ReplayOrConflict(existing, requestFingerprint);
            if (existing?.ReleaseExpiredIdempotencyKey(now) == true)
                await db.SaveChangesAsync(cancellationToken);

            var sourceFingerprint = AiJobSourceFingerprint.ToCanonicalHex(
                AiJobSourceFingerprint.Compute(source.PrivateNoteId, source.OrderedClipIds));
            if (await HasActiveJobForSourceAsync(ownerUserId, sourceFingerprint, null, cancellationToken))
                return AiJobCreateResult.Conflict(AiJobConflictCodes.SourceAlreadyProcessing);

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

    public async Task<AiJobRetryResult> RetryAsync(
        Guid ownerUserId,
        Guid jobId,
        long expectedExecutionNumber,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (ownerUserId == Guid.Empty || jobId == Guid.Empty || expectedExecutionNumber < 1)
            return AiJobRetryResult.Conflict("validation_error");

        var requestFingerprint = RetryFingerprint(jobId, expectedExecutionNumber);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var retryLockKey = $"{RetryOperation}|{ownerUserId:N}|{jobId:N}|{idempotencyKey}";
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({retryLockKey}, 0))",
            cancellationToken);

        var existingOperation = await FindRetryOperationAsync(ownerUserId, jobId, idempotencyKey, cancellationToken);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (existingOperation is not null && existingOperation.ExpiresAtUtc > now)
        {
            if (!string.Equals(existingOperation.RequestFingerprint, requestFingerprint, StringComparison.Ordinal))
                return AiJobRetryResult.Conflict("idempotency_conflict");

            var replay = await GetAsync(ownerUserId, jobId, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return replay is null
                ? AiJobRetryResult.Conflict("not_found")
                : AiJobRetryResult.Success(replay, true);
        }

        if (existingOperation is not null)
        {
            db.CustomerCreationOperations.Remove(existingOperation);
            await db.SaveChangesAsync(cancellationToken);
        }

        var observedJob = await GetAsync(ownerUserId, jobId, cancellationToken);
        if (observedJob is null) return AiJobRetryResult.Conflict("not_found");
        if (observedJob.ExecutionNumber != expectedExecutionNumber)
            return AiJobRetryResult.Conflict("execution_conflict");

        // Keep the same lock order as note edits/deletion: parent note first,
        // then the AI job row. This prevents source deletion from racing a retry.
        var source = await privateNoteJobSource.ResolveJobSourceAsync(
            ownerUserId, observedJob.PrivateNoteId, observedJob.SourceClipIds, cancellationToken);

        // Another identical retry may have committed while this request waited
        // for the parent note lock. Re-read its idempotency row after the lock.
        existingOperation = await FindRetryOperationAsync(ownerUserId, jobId, idempotencyKey, cancellationToken);
        if (existingOperation is not null && existingOperation.ExpiresAtUtc > now)
        {
            if (!string.Equals(existingOperation.RequestFingerprint, requestFingerprint, StringComparison.Ordinal))
                return AiJobRetryResult.Conflict("idempotency_conflict");

            var replay = await GetAsync(ownerUserId, jobId, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return replay is null
                ? AiJobRetryResult.Conflict("not_found")
                : AiJobRetryResult.Success(replay, true);
        }
        if (existingOperation is not null)
        {
            db.CustomerCreationOperations.Remove(existingOperation);
            await db.SaveChangesAsync(cancellationToken);
        }

        if (source is null)
        {
            await MarkRetrySourceFailureAsync(observedJob, AiJobFailureCodes.SourceUnavailable, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return AiJobRetryResult.Conflict("source_unavailable");
        }
        if (!IsSourceDurationWithinLimit(source.TotalDurationSeconds))
            return AiJobRetryResult.Conflict(AiJobFailureCodes.SourceDurationExceeded);

        var job = await db.AiJobs.FromSqlInterpolated($"""
                SELECT * FROM "dictatia"."AIJobs"
                WHERE "Id" = {jobId} AND "OwnerUserId" = {ownerUserId}
                FOR UPDATE
                """)
            .AsNoTracking()
            .SingleOrDefaultAsync(cancellationToken);
        if (job is null) return AiJobRetryResult.Conflict("not_found");
        if (await memberships.GetForUserAsync(ownerUserId, cancellationToken) is null)
            return AiJobRetryResult.Conflict("owner_inactive");
        if (job.ExecutionNumber != expectedExecutionNumber)
            return AiJobRetryResult.Conflict("execution_conflict");
        if (job.Status != AiJobStatuses.Failed || !job.LastFailureRecoverable)
            return AiJobRetryResult.Conflict("retry_not_allowed");

        var currentFingerprint = AiJobSourceFingerprint.ToCanonicalHex(
            AiJobSourceFingerprint.Compute(source.PrivateNoteId, source.OrderedClipIds));
        if (!AiJobSourceFingerprint.Matches(currentFingerprint, job.SourceFingerprint) ||
            !source.OrderedClipIds.SequenceEqual(job.SourceClipIds))
        {
            await MarkRetrySourceFailureAsync(job, AiJobFailureCodes.SourceIncompatible, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return AiJobRetryResult.Conflict("source_incompatible");
        }

        if (await HasActiveJobForSourceAsync(ownerUserId, currentFingerprint, job.Id, cancellationToken))
            return AiJobRetryResult.Conflict(AiJobConflictCodes.SourceAlreadyProcessing);

        if (job.ResultJson is not null)
        {
            var validationLease = new AiJobLease(
                job.Id,
                ownerUserId,
                job.PrivateNoteId,
                job.SourceClipIds,
                job.SourceFingerprint,
                Guid.NewGuid(),
                job.ExecutionNumber,
                job.AutomaticAttemptsInExecution,
                job.LeaseGeneration,
                timeProvider.GetUtcNow().UtcDateTime);
            if (!resultValidator.TryReadPartial(job.ResultJson, validationLease, out _))
            {
                await MarkRetrySourceFailureAsync(job, AiJobFailureCodes.PartialResultInvalid, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return AiJobRetryResult.Conflict("partial_result_invalid");
            }
        }

        var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "dictatia"."AIJobs"
            SET "Status" = {AiJobStatuses.Pending},
                "ExecutionNumber" = "ExecutionNumber" + 1,
                "AutomaticAttemptsInExecution" = 0,
                "NextAttemptAtUtc" = NULL,
                "LastFailureCode" = NULL,
                "LastFailureRecoverable" = FALSE,
                "UpdatedAtUtc" = clock_timestamp()
            WHERE "Id" = {jobId}
              AND "OwnerUserId" = {ownerUserId}
              AND "Status" = {AiJobStatuses.Failed}
              AND "ExecutionNumber" = {expectedExecutionNumber}
              AND "LastFailureRecoverable" = TRUE
            """, cancellationToken);
        if (updated != 1) return AiJobRetryResult.Conflict("retry_not_allowed");

        db.CustomerCreationOperations.Add(new CustomerCreationOperation(
            "user", ownerUserId, RetryOperation, idempotencyKey, requestFingerprint,
            customerId: null, targetCustomerId: jobId, addressId: null, now));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var retriedJob = await GetAsync(ownerUserId, jobId, cancellationToken);
        return retriedJob is null
            ? AiJobRetryResult.Conflict("not_found")
            : AiJobRetryResult.Success(retriedJob, false);
    }

    public async Task<AiJobListResult> ListAsync(Guid ownerUserId, AiJobListQuery query, CancellationToken cancellationToken)
    {
        var ownerJobs = db.AiJobs.AsNoTracking().Where(job => job.OwnerUserId == ownerUserId);
        if (query.PrivateNoteId is { } privateNoteId)
            ownerJobs = ownerJobs.Where(job => job.PrivateNoteId == privateNoteId);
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
        return AiJobSourceFingerprint.Compute(privateNoteId, clipIds);
    }

    private Task<CustomerCreationOperation?> FindRetryOperationAsync(
        Guid ownerUserId,
        Guid jobId,
        string idempotencyKey,
        CancellationToken cancellationToken) =>
        db.CustomerCreationOperations.SingleOrDefaultAsync(operation =>
            operation.ActorKind == "user" && operation.ActorId == ownerUserId &&
            operation.Operation == RetryOperation && operation.TargetCustomerId == jobId &&
            operation.IdempotencyKey == idempotencyKey, cancellationToken);

    private async Task MarkRetrySourceFailureAsync(AiJob job, string failureCode, CancellationToken cancellationToken)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "dictatia"."AIJobs"
            SET "LastFailureCode" = {failureCode},
                "LastFailureRecoverable" = FALSE,
                "NextAttemptAtUtc" = NULL,
                "UpdatedAtUtc" = clock_timestamp()
            WHERE "Id" = {job.Id}
              AND "OwnerUserId" = {job.OwnerUserId}
              AND "Status" = {AiJobStatuses.Failed}
              AND "ExecutionNumber" = {job.ExecutionNumber}
            """, cancellationToken);
    }

    private static string RetryFingerprint(Guid jobId, long expectedExecutionNumber)
    {
        var payload = $"{jobId:N}|{expectedExecutionNumber}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }

    private bool IsSourceDurationWithinLimit(double durationSeconds) =>
        double.IsFinite(durationSeconds) && durationSeconds > 0 &&
        durationSeconds <= resultLimits.Value.MaxSourceDurationSeconds + 0.001;

    private Task<bool> HasActiveJobForSourceAsync(
        Guid ownerUserId,
        string sourceFingerprint,
        Guid? excludedJobId,
        CancellationToken cancellationToken)
    {
        var activeJobs = db.AiJobs.AsNoTracking().Where(job =>
            job.OwnerUserId == ownerUserId &&
            job.SourceFingerprint == sourceFingerprint &&
            (job.Status == AiJobStatuses.Pending || job.Status == AiJobStatuses.Processing));
        if (excludedJobId is { } jobId)
            activeJobs = activeJobs.Where(job => job.Id != jobId);
        return activeJobs.AnyAsync(cancellationToken);
    }
}
