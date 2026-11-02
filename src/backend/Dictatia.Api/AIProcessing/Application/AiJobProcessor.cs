using System.Text.Json;
using Dictatia.Api.AIProcessing.Domain;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Infrastructure;
using Dictatia.Api.Recordings.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using Dictatia.Api.AIProcessing.Infrastructure;

namespace Dictatia.Api.AIProcessing.Application;

public sealed class AiJobProcessor(
    DictatiaDbContext db,
    ActiveMembershipService memberships,
    IPrivateNoteJobSource privateNoteJobSource,
    IAiTranscriptionProvider transcriptionProvider,
    IAiExtractionProvider extractionProvider,
    IOptions<AiJobWorkerOptions> options,
    ILogger<AiJobProcessor> logger)
{
    private static readonly JsonSerializerOptions ResultJsonOptions = new(JsonSerializerDefaults.Web);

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

        AiTranscriptionOutput transcription;
        AiExtractionOutput extraction;
        try
        {
            transcription = await transcriptionProvider.TranscribeAsync(
                new AiTranscriptionRequest(lease.PrivateNoteId, lease.OrderedClipIds), cancellationToken);
            extraction = await extractionProvider.ExtractAsync(
                new AiExtractionRequest(transcription.Transcript), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Leave the lease in PostgreSQL; another instance can recover it after expiration.
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning("AI job provider failed. FailureType={FailureType}", exception.GetType().Name);
            await FailAsync(lease, cancellationToken);
            return true;
        }

        await using var resultTransaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await memberships.GetForUserAsync(lease.OwnerUserId, cancellationToken) is null ||
            !await privateNoteJobSource.LockJobSourceForResultAsync(
                lease.OwnerUserId, lease.PrivateNoteId, lease.OrderedClipIds, cancellationToken))
        {
            await FailAsync(lease, cancellationToken);
            await resultTransaction.CommitAsync(cancellationToken);
            return true;
        }

        var result = new AiJobResult(
            1,
            new AiJobResultSource(lease.PrivateNoteId, lease.OrderedClipIds.ToArray()),
            AiJobStatuses.Completed,
            transcription.Transcript,
            new AiJobResultExtraction(extraction.Summary, extraction.KeyPoints.ToArray()),
            new AiJobResultProviders(
                transcription.Provider,
                transcription.Model,
                extraction.Provider,
                extraction.Model));

        await CompleteAsync(lease, result, cancellationToken);
        await resultTransaction.CommitAsync(cancellationToken);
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
                RETURNING job."Id", job."OwnerUserId", job."PrivateNoteId", job."SourceClipIds", job."LeaseGeneration", job."LeaseExpiresAtUtc"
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
                    workerId,
                    reader.GetInt64(4),
                    reader.GetDateTime(5));
            }
        }
        await transaction.CommitAsync(cancellationToken);
        return lease;
    }

    public async Task<bool> CompleteAsync(AiJobLease lease, AiJobResult result, CancellationToken cancellationToken)
    {
        if (result.SchemaVersion != 1 ||
            result.Status != AiJobStatuses.Completed ||
            result.Source.PrivateNoteId != lease.PrivateNoteId ||
            !result.Source.ClipIds.SequenceEqual(lease.OrderedClipIds))
            throw new ArgumentException("The result does not match the claimed source.", nameof(result));

        var resultJson = JsonSerializer.Serialize(result, ResultJsonOptions);
        var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "dictatia"."AIJobs"
            SET "Status" = {AiJobStatuses.Completed},
                "ResultJson" = {resultJson}::jsonb,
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
        return updated == 1;
    }

    public async Task<bool> FailAsync(AiJobLease lease, CancellationToken cancellationToken)
    {
        var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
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
        return updated == 1;
    }

    private static void AddParameter(System.Data.Common.DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
