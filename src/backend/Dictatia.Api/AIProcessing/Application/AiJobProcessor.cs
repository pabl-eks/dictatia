using Dictatia.Api.AIProcessing.Domain;
using Dictatia.Api.AIProcessing.Infrastructure;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Infrastructure;
using Dictatia.Api.Recordings.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;

namespace Dictatia.Api.AIProcessing.Application;

public sealed class AiJobProcessor(
    DictatiaDbContext db,
    ActiveMembershipService memberships,
    IPrivateNoteJobSource privateNoteJobSource,
    IAiTranscriptionProvider transcriptionProvider,
    IAiExtractionProvider extractionProvider,
    AiJobResultValidator resultValidator,
    IOptions<AiJobWorkerOptions> options,
    ILogger<AiJobProcessor> logger)
{
    public async Task<bool> ProcessNextAsync(Guid workerId, CancellationToken cancellationToken)
    {
        var lease = await ClaimNextAsync(workerId, cancellationToken);
        if (lease is null) return false;

        if (await memberships.GetForUserAsync(lease.OwnerUserId, cancellationToken) is null ||
            !await privateNoteJobSource.IsJobSourceAvailableAsync(
                lease.OwnerUserId, lease.PrivateNoteId, lease.OrderedClipIds, cancellationToken))
        {
            await FailAsync(lease, cancellationToken);
            return true;
        }

        var currentJob = await LoadCurrentJobAsync(lease, cancellationToken);
        if (currentJob is null) return true;

        var expectedJson = currentJob.ResultJson;
        var progress = ReadProgress(expectedJson, lease);
        if (progress is null)
        {
            await FailAsync(lease, cancellationToken);
            return true;
        }

        while (progress.Transcriptions.Count < lease.OrderedClipIds.Count)
        {
            // Refresh progress and verify the lease with PostgreSQL time before each provider call.
            currentJob = await LoadCurrentJobAsync(lease, cancellationToken);
            if (currentJob is null) return true;
            expectedJson = currentJob.ResultJson;
            progress = ReadProgress(expectedJson, lease);
            if (progress is null)
            {
                await FailAsync(lease, cancellationToken);
                return true;
            }

            if (progress.Transcriptions.Count == lease.OrderedClipIds.Count) break;
            var clipId = lease.OrderedClipIds[progress.Transcriptions.Count];

            AiTranscriptionOutput transcription;
            try
            {
                transcription = await transcriptionProvider.TranscribeAsync(
                    new AiTranscriptionRequest(lease.PrivateNoteId, clipId), cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Leave the lease and the last committed prefix for recovery after expiry.
                throw;
            }
            catch (Exception exception)
            {
                logger.LogWarning("AI job transcription failed. FailureType={FailureType}", exception.GetType().Name);
                await FailAsync(lease, cancellationToken);
                return true;
            }

            if (!resultValidator.TryAppendTranscription(
                    progress, lease, clipId, transcription, out var updatedProgress, out var updatedJson))
            {
                logger.LogWarning("AI job transcription output rejected. FailureType=Validation");
                await FailAsync(lease, cancellationToken);
                return true;
            }

            if (!await PersistPartialAsync(lease, expectedJson, updatedJson!, cancellationToken)) return true;
            progress = updatedProgress!;
            expectedJson = updatedJson;
        }

        AiExtractionOutput extraction;
        try
        {
            var orderedTranscript = string.Join(
                "\n\n",
                progress.Transcriptions.Select(item => $"Clip {item.ClipId:D}\n{item.Transcript}"));
            extraction = await extractionProvider.ExtractAsync(new AiExtractionRequest(orderedTranscript), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning("AI job extraction failed. FailureType={FailureType}", exception.GetType().Name);
            await FailAsync(lease, cancellationToken);
            return true;
        }

        if (!resultValidator.TryComplete(progress, lease, extraction, out var completed, out var completedJson))
        {
            logger.LogWarning("AI job extraction output rejected. FailureType=Validation");
            await FailAsync(lease, cancellationToken);
            return true;
        }

        await CompleteAsync(lease, expectedJson, completedJson!, cancellationToken);
        return true;
    }

    public async Task<AiJobLease?> ClaimNextAsync(Guid workerId, CancellationToken cancellationToken)
    {
        if (workerId == Guid.Empty) throw new ArgumentException("A worker identifier is required.", nameof(workerId));

        var leaseSeconds = options.Value.LeaseDurationSeconds;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText = """
            WITH candidate AS (
                SELECT "Id"
                FROM "dictatia"."AIJobs"
                WHERE "Status" = @pendingStatus
                   OR ("Status" = @processingStatus AND "LeaseExpiresAtUtc" <= clock_timestamp())
                ORDER BY "CreatedAtUtc", "Id"
                LIMIT 1
                FOR UPDATE SKIP LOCKED
            ), claimed AS (
                UPDATE "dictatia"."AIJobs" AS job
                SET "Status" = @claimedStatus,
                    "LeaseOwnerId" = @workerId,
                    "LeaseExpiresAtUtc" = clock_timestamp() + make_interval(secs => @leaseDurationSeconds::double precision),
                    "LeaseGeneration" = job."LeaseGeneration" + 1,
                    "UpdatedAtUtc" = clock_timestamp()
                FROM candidate
                WHERE job."Id" = candidate."Id"
                RETURNING job."Id", job."OwnerUserId", job."PrivateNoteId", job."SourceClipIds",
                          job."SourceFingerprint", job."LeaseGeneration", job."LeaseExpiresAtUtc"
            )
            SELECT * FROM claimed
            """;
        AddParameter(command, "pendingStatus", AiJobStatuses.Pending);
        AddParameter(command, "processingStatus", AiJobStatuses.Processing);
        AddParameter(command, "claimedStatus", AiJobStatuses.Processing);
        AddParameter(command, "workerId", workerId);
        AddParameter(command, "leaseDurationSeconds", leaseSeconds);

        AiJobLease? lease = null;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (await reader.ReadAsync(cancellationToken))
            {
                lease = new AiJobLease(
                    reader.GetGuid(0),
                    reader.GetGuid(1),
                    reader.GetGuid(2),
                    reader.GetFieldValue<Guid[]>(3),
                    reader.GetString(4),
                    workerId,
                    reader.GetInt64(5),
                    reader.GetDateTime(6));
            }
        }

        await transaction.CommitAsync(cancellationToken);
        return lease;
    }

    private AiJobMultiClipResult? ReadProgress(string? json, AiJobLease lease)
    {
        if (json is null) return resultValidator.CreateEmptyPartial(lease);
        return resultValidator.TryReadPartial(json, lease, out var progress) ? progress : null;
    }

    private Task<AiJob?> LoadCurrentJobAsync(AiJobLease lease, CancellationToken cancellationToken) =>
        db.AiJobs.FromSqlInterpolated($"""
                SELECT * FROM "dictatia"."AIJobs"
                WHERE "Id" = {lease.JobId}
                  AND "OwnerUserId" = {lease.OwnerUserId}
                  AND "Status" = {AiJobStatuses.Processing}
                  AND "LeaseOwnerId" = {lease.WorkerId}
                  AND "LeaseGeneration" = {lease.Generation}
                  AND "LeaseExpiresAtUtc" > clock_timestamp()
                """)
            .AsNoTracking()
            .SingleOrDefaultAsync(cancellationToken);

    private async Task<bool> PersistPartialAsync(
        AiJobLease lease,
        string? expectedJson,
        string updatedJson,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await memberships.GetForUserAsync(lease.OwnerUserId, cancellationToken) is null ||
            !await privateNoteJobSource.LockJobSourceForResultAsync(
                lease.OwnerUserId, lease.PrivateNoteId, lease.OrderedClipIds, cancellationToken))
        {
            await FailAsync(lease, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return false;
        }

        var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "dictatia"."AIJobs"
            SET "ResultJson" = {updatedJson}::jsonb,
                "UpdatedAtUtc" = clock_timestamp()
            WHERE "Id" = {lease.JobId}
              AND "OwnerUserId" = {lease.OwnerUserId}
              AND "Status" = {AiJobStatuses.Processing}
              AND "LeaseOwnerId" = {lease.WorkerId}
              AND "LeaseGeneration" = {lease.Generation}
              AND "LeaseExpiresAtUtc" > clock_timestamp()
              AND "ResultJson" IS NOT DISTINCT FROM {expectedJson}::jsonb
            """, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return updated == 1;
    }

    private async Task CompleteAsync(
        AiJobLease lease,
        string? expectedJson,
        string completedJson,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await memberships.GetForUserAsync(lease.OwnerUserId, cancellationToken) is null ||
            !await privateNoteJobSource.LockJobSourceForResultAsync(
                lease.OwnerUserId, lease.PrivateNoteId, lease.OrderedClipIds, cancellationToken))
        {
            await FailAsync(lease, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return;
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "dictatia"."AIJobs"
            SET "Status" = {AiJobStatuses.Completed},
                "ResultJson" = {completedJson}::jsonb,
                "LeaseOwnerId" = NULL,
                "LeaseExpiresAtUtc" = NULL,
                "UpdatedAtUtc" = clock_timestamp()
            WHERE "Id" = {lease.JobId}
              AND "OwnerUserId" = {lease.OwnerUserId}
              AND "Status" = {AiJobStatuses.Processing}
              AND "LeaseOwnerId" = {lease.WorkerId}
              AND "LeaseGeneration" = {lease.Generation}
              AND "LeaseExpiresAtUtc" > clock_timestamp()
              AND "ResultJson" IS NOT DISTINCT FROM {expectedJson}::jsonb
            """, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private Task<int> FailAsync(AiJobLease lease, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "dictatia"."AIJobs"
            SET "Status" = {AiJobStatuses.Failed},
                "LeaseOwnerId" = NULL,
                "LeaseExpiresAtUtc" = NULL,
                "UpdatedAtUtc" = clock_timestamp()
            WHERE "Id" = {lease.JobId}
              AND "OwnerUserId" = {lease.OwnerUserId}
              AND "Status" = {AiJobStatuses.Processing}
              AND "LeaseOwnerId" = {lease.WorkerId}
              AND "LeaseGeneration" = {lease.Generation}
              AND "LeaseExpiresAtUtc" > clock_timestamp()
            """, cancellationToken);

    private static void AddParameter(System.Data.Common.DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
