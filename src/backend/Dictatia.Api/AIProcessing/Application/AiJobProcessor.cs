using Dictatia.Api.AIProcessing.Domain;
using Dictatia.Api.AIProcessing.Infrastructure;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Dictatia.Api.Recordings.Application;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;

namespace Dictatia.Api.AIProcessing.Application;

public sealed class AiJobProcessor(
    DictatiaDbContext db,
    IServiceScopeFactory scopeFactory,
    ActiveMembershipService memberships,
    IPrivateNoteJobSource privateNoteJobSource,
    IAiTranscriptionProvider transcriptionProvider,
    IAiExtractionProvider extractionProvider,
    AiJobResultValidator resultValidator,
    IOptions<AiJobWorkerOptions> options,
    IOptions<AiJobResultLimitsOptions> resultLimits,
    ILogger<AiJobProcessor> logger)
{
    private static readonly JsonSerializerOptions TranscriptJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private const int MaximumAutomaticAttempts = 3;
    private const int InitialBackoffSeconds = 5;
    private const int MaximumBackoffSeconds = 60;

    public async Task<bool> ProcessNextAsync(Guid workerId, CancellationToken cancellationToken)
    {
        var lease = await ClaimNextAsync(workerId, cancellationToken);
        if (lease is null) return false;

        using var processingCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var heartbeatStop = new CancellationTokenSource();
        var leaseLost = 0;
        var heartbeat = RunHeartbeatAsync(lease, heartbeatStop.Token, () =>
        {
            Interlocked.Exchange(ref leaseLost, 1);
            try { processingCancellation.Cancel(); }
            catch (ObjectDisposedException) { }
        });

        try
        {
            try
            {
                await ProcessClaimedJobAsync(lease, processingCancellation.Token);
            }
            catch (OperationCanceledException) when (Volatile.Read(ref leaseLost) != 0)
            {
                // A stale worker abandons its local work and does not change job state.
            }

            return true;
        }
        finally
        {
            heartbeatStop.Cancel();
            await heartbeat;
        }
    }

    public async Task<AiJobLease?> ClaimNextAsync(Guid workerId, CancellationToken cancellationToken)
    {
        if (workerId == Guid.Empty) throw new ArgumentException("A worker identifier is required.", nameof(workerId));

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText = """
            WITH expired_candidate AS (
                SELECT "Id", "AutomaticAttemptsInExecution"
                FROM "dictatia"."AIJobs"
                WHERE "Status" = @processingStatus
                  AND "LeaseExpiresAtUtc" <= clock_timestamp()
                ORDER BY "LeaseExpiresAtUtc", "Id"
                LIMIT 1
                FOR UPDATE SKIP LOCKED
            ), recovered AS (
                UPDATE "dictatia"."AIJobs" AS job
                SET "Status" = CASE
                        WHEN expired."AutomaticAttemptsInExecution" < @maximumAttempts THEN @pendingStatus
                        ELSE @failedStatus
                    END,
                    "NextAttemptAtUtc" = CASE
                        WHEN expired."AutomaticAttemptsInExecution" < @maximumAttempts
                        THEN clock_timestamp() + make_interval(secs => LEAST(
                            @maximumBackoffSeconds::double precision,
                            @initialBackoffSeconds::double precision *
                                power(2::double precision, GREATEST(0, expired."AutomaticAttemptsInExecution" - 1))))
                        ELSE NULL
                    END,
                    "LastFailureCode" = @workerInterruptedCode,
                    "LastFailureRecoverable" = TRUE,
                    "LeaseOwnerId" = NULL,
                    "LeaseExpiresAtUtc" = NULL,
                    "UpdatedAtUtc" = clock_timestamp()
                FROM expired_candidate AS expired
                WHERE job."Id" = expired."Id"
                RETURNING job."Id"
            ), candidate AS (
                SELECT "Id"
                FROM "dictatia"."AIJobs"
                WHERE "Status" = @pendingStatus
                  AND ("NextAttemptAtUtc" IS NULL OR "NextAttemptAtUtc" <= clock_timestamp())
                  AND "AutomaticAttemptsInExecution" < @maximumAttempts
                ORDER BY "CreatedAtUtc", "Id"
                LIMIT 1
                FOR UPDATE SKIP LOCKED
            ), claimed AS (
                UPDATE "dictatia"."AIJobs" AS job
                SET "Status" = @processingStatus,
                    "LeaseOwnerId" = @workerId,
                    "LeaseExpiresAtUtc" = clock_timestamp() + make_interval(secs => @leaseDurationSeconds::double precision),
                    "LeaseGeneration" = job."LeaseGeneration" + 1,
                    "AutomaticAttemptsInExecution" = job."AutomaticAttemptsInExecution" + 1,
                    "TotalAutomaticAttempts" = job."TotalAutomaticAttempts" + 1,
                    "NextAttemptAtUtc" = NULL,
                    "LastFailureCode" = NULL,
                    "LastFailureRecoverable" = FALSE,
                    "UpdatedAtUtc" = clock_timestamp()
                FROM candidate
                WHERE job."Id" = candidate."Id"
                RETURNING job."Id", job."OwnerUserId", job."PrivateNoteId", job."SourceClipIds",
                          job."SourceFingerprint", job."ExecutionNumber", job."AutomaticAttemptsInExecution",
                          job."LeaseGeneration", job."LeaseExpiresAtUtc"
            )
            SELECT * FROM claimed
            """;
        AddParameter(command, "pendingStatus", AiJobStatuses.Pending);
        AddParameter(command, "processingStatus", AiJobStatuses.Processing);
        AddParameter(command, "failedStatus", AiJobStatuses.Failed);
        AddParameter(command, "workerId", workerId);
        AddParameter(command, "maximumAttempts", MaximumAutomaticAttempts);
        AddParameter(command, "leaseDurationSeconds", options.Value.LeaseDurationSeconds);
        AddParameter(command, "initialBackoffSeconds", InitialBackoffSeconds);
        AddParameter(command, "maximumBackoffSeconds", MaximumBackoffSeconds);
        AddParameter(command, "workerInterruptedCode", AiJobFailureCodes.WorkerInterrupted);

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
                    reader.GetInt32(6),
                    reader.GetInt64(7),
                    reader.GetDateTime(8));
            }
        }

        await transaction.CommitAsync(cancellationToken);
        return lease;
    }

    private async Task ProcessClaimedJobAsync(AiJobLease lease, CancellationToken cancellationToken)
    {
        if (await memberships.GetForUserAsync(lease.OwnerUserId, cancellationToken) is null)
        {
            await FailAsync(lease, AiJobFailureCodes.OwnerInactive, recoverable: false, cancellationToken);
            return;
        }

        if (!await privateNoteJobSource.IsJobSourceAvailableAsync(
                lease.OwnerUserId, lease.PrivateNoteId, lease.OrderedClipIds, cancellationToken))
        {
            await FailAsync(lease, AiJobFailureCodes.SourceUnavailable, recoverable: false, cancellationToken);
            return;
        }
        if (!await EnsureSourceDurationWithinLimitAsync(lease, cancellationToken)) return;

        var currentJob = await LoadCurrentJobAsync(lease, cancellationToken);
        if (currentJob is null) return;

        var expectedJson = currentJob.ResultJson;
        var progress = ReadProgress(expectedJson, lease);
        if (progress is null)
        {
            await FailAsync(lease, AiJobFailureCodes.PartialResultInvalid, recoverable: false, cancellationToken);
            return;
        }

        while (progress.Transcriptions.Count < lease.OrderedClipIds.Count)
        {
            // Refresh the persisted checkpoint and verify the current lease before each provider call.
            currentJob = await LoadCurrentJobAsync(lease, cancellationToken);
            if (currentJob is null) return;
            expectedJson = currentJob.ResultJson;
            progress = ReadProgress(expectedJson, lease);
            if (progress is null)
            {
                await FailAsync(lease, AiJobFailureCodes.PartialResultInvalid, recoverable: false, cancellationToken);
                return;
            }

            if (progress.Transcriptions.Count == lease.OrderedClipIds.Count) break;
            var clipId = lease.OrderedClipIds[progress.Transcriptions.Count];
            if (await memberships.GetForUserAsync(lease.OwnerUserId, cancellationToken) is null)
            {
                await FailAsync(lease, AiJobFailureCodes.OwnerInactive, recoverable: false, cancellationToken);
                return;
            }
            if (!await EnsureSourceDurationWithinLimitAsync(lease, cancellationToken)) return;

            var sourceClip = await privateNoteJobSource.OpenJobClipAsync(
                lease.OwnerUserId, lease.PrivateNoteId, clipId, cancellationToken);
            if (sourceClip is null)
            {
                await FailAsync(lease, AiJobFailureCodes.SourceUnavailable, recoverable: false, cancellationToken);
                return;
            }

            await using var audioStream = sourceClip.Content;
            if (!audioStream.CanRead || !audioStream.CanSeek || audioStream.Length <= 0 ||
                audioStream.Length != sourceClip.ByteLength)
            {
                logger.LogWarning("AI job source audio metadata did not match its stream. FailureType=InvalidSourceStream");
                await FailAsync(lease, AiJobFailureCodes.SourceIncompatible, recoverable: false, cancellationToken);
                return;
            }
            var actualByteLength = audioStream.Length;
            audioStream.Position = 0;

            // Recheck the live lease and current source after opening the stream and immediately before transmission.
            if (await LoadCurrentJobAsync(lease, cancellationToken) is null) return;
            if (await memberships.GetForUserAsync(lease.OwnerUserId, cancellationToken) is null)
            {
                await FailAsync(lease, AiJobFailureCodes.OwnerInactive, recoverable: false, cancellationToken);
                return;
            }
            if (!await EnsureSourceDurationWithinLimitAsync(lease, cancellationToken)) return;

            AiTranscriptionOutput transcription;
            try
            {
                transcription = await transcriptionProvider.TranscribeAsync(
                    new AiTranscriptionRequest(
                        lease.PrivateNoteId, clipId, audioStream, sourceClip.ContentType, actualByteLength),
                    cancellationToken);
            }
            catch (AiProviderException exception)
            {
                logger.LogWarning(
                    "AI job transcription provider failure. FailureCode={FailureCode} Recoverable={Recoverable}",
                    exception.FailureCode, exception.Recoverable);
                await FailAsync(lease, exception.FailureCode, exception.Recoverable, cancellationToken);
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException exception)
            {
                logger.LogWarning("AI job transcription timed out. FailureType={FailureType}", exception.GetType().Name);
                await FailAsync(lease, AiJobFailureCodes.ProviderTimeout, recoverable: true, cancellationToken);
                return;
            }
            catch (TimeoutException exception)
            {
                logger.LogWarning("AI job transcription timed out. FailureType={FailureType}", exception.GetType().Name);
                await FailAsync(lease, AiJobFailureCodes.ProviderTimeout, recoverable: true, cancellationToken);
                return;
            }
            catch (Exception exception)
            {
                logger.LogWarning("AI job transcription failed. FailureType={FailureType}", exception.GetType().Name);
                await FailAsync(lease, AiJobFailureCodes.ProviderFailure, recoverable: true, cancellationToken);
                return;
            }

            if (!resultValidator.TryAppendTranscription(
                    progress, lease, clipId, transcription, out var updatedProgress, out var updatedJson, out var outputFailureCode))
            {
                logger.LogWarning("AI job transcription output rejected. FailureType=Validation");
                await FailAsync(lease, outputFailureCode!, recoverable: false, cancellationToken);
                return;
            }

            if (!await PersistPartialAsync(lease, expectedJson, updatedJson!, cancellationToken)) return;
            progress = updatedProgress!;
            expectedJson = updatedJson;
        }

        // A lease can expire immediately after the final transcription checkpoint.
        // Recheck before starting extraction to avoid work by an obsolete worker.
        currentJob = await LoadCurrentJobAsync(lease, cancellationToken);
        if (currentJob is null) return;
        expectedJson = currentJob.ResultJson;
        progress = ReadProgress(expectedJson, lease);
        if (progress is null || progress.Transcriptions.Count != lease.OrderedClipIds.Count)
        {
            await FailAsync(lease, AiJobFailureCodes.PartialResultInvalid, recoverable: false, cancellationToken);
            return;
        }
        if (await memberships.GetForUserAsync(lease.OwnerUserId, cancellationToken) is null)
        {
            await FailAsync(lease, AiJobFailureCodes.OwnerInactive, recoverable: false, cancellationToken);
            return;
        }

        AiExtractionOutput extraction;
        try
        {
            var orderedTranscript = JsonSerializer.Serialize(
                progress.Transcriptions.Select(item => new { clipId = item.ClipId, transcript = item.Transcript }),
                TranscriptJsonOptions);
            extraction = await extractionProvider.ExtractAsync(new AiExtractionRequest(orderedTranscript), cancellationToken);
        }
        catch (AiProviderException exception)
        {
            logger.LogWarning(
                "AI job extraction provider failure. FailureCode={FailureCode} Recoverable={Recoverable}",
                exception.FailureCode, exception.Recoverable);
            await FailAsync(lease, exception.FailureCode, exception.Recoverable, cancellationToken);
            return;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException exception)
        {
            logger.LogWarning("AI job extraction timed out. FailureType={FailureType}", exception.GetType().Name);
            await FailAsync(lease, AiJobFailureCodes.ProviderTimeout, recoverable: true, cancellationToken);
            return;
        }
        catch (TimeoutException exception)
        {
            logger.LogWarning("AI job extraction timed out. FailureType={FailureType}", exception.GetType().Name);
            await FailAsync(lease, AiJobFailureCodes.ProviderTimeout, recoverable: true, cancellationToken);
            return;
        }
        catch (Exception exception)
        {
            logger.LogWarning("AI job extraction failed. FailureType={FailureType}", exception.GetType().Name);
            await FailAsync(lease, AiJobFailureCodes.ProviderFailure, recoverable: true, cancellationToken);
            return;
        }

        if (!resultValidator.TryComplete(
                progress, lease, extraction, out var completed, out var completedJson,
                out var extractionFailureCode, out var validationFailureReason))
        {
            logger.LogWarning(
                "AI job extraction output rejected. FailureType=Validation ValidationReason={ValidationReason}",
                validationFailureReason ?? "unknown");
            await FailAsync(lease, extractionFailureCode!, recoverable: false, cancellationToken);
            return;
        }

        if (completed!.Warnings?.Contains(AiJobResultWarningCodes.UnverifiedExtractionItemsOmitted) == true)
            logger.LogWarning(
                "AI job extraction omitted items with unverified transcript evidence. WarningCode={WarningCode}",
                AiJobResultWarningCodes.UnverifiedExtractionItemsOmitted);
        if (completed.Warnings?.Contains(AiJobResultWarningCodes.TemporalLinkUnresolved) == true)
            logger.LogWarning("AI job optional temporal relationship requires owner review. WarningCode={WarningCode}",
                AiJobResultWarningCodes.TemporalLinkUnresolved);

        await CompleteAsync(lease, expectedJson, completedJson!, cancellationToken);
    }

    private async Task RunHeartbeatAsync(
        AiJobLease lease,
        CancellationToken heartbeatStopToken,
        Action cancelAsStale)
    {
        try
        {
            while (!heartbeatStopToken.IsCancellationRequested)
            {
                await Task.Delay(options.Value.LeaseRenewalIntervalMilliseconds, heartbeatStopToken);
                if (heartbeatStopToken.IsCancellationRequested) return;

                try
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    var heartbeatDb = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
                    await using var transaction = await heartbeatDb.Database.BeginTransactionAsync(heartbeatStopToken);
                    var renewed = await heartbeatDb.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE "dictatia"."AIJobs"
                        SET "LeaseExpiresAtUtc" = clock_timestamp() +
                                make_interval(secs => {options.Value.LeaseDurationSeconds}::double precision),
                            "UpdatedAtUtc" = clock_timestamp()
                        WHERE "Id" = {lease.JobId}
                          AND "OwnerUserId" = {lease.OwnerUserId}
                          AND "Status" = {AiJobStatuses.Processing}
                          AND "LeaseOwnerId" = {lease.WorkerId}
                          AND "LeaseGeneration" = {lease.Generation}
                          AND "LeaseExpiresAtUtc" > clock_timestamp()
                          AND EXISTS (
                              SELECT 1 FROM "dictatia"."Memberships" AS membership
                              WHERE membership."InstanceId" = {Instance.SingletonId}
                                AND membership."UserId" = {lease.OwnerUserId}
                                AND membership."IsActive" = TRUE
                          )
                        """, heartbeatStopToken);
                    await transaction.CommitAsync(heartbeatStopToken);
                    if (renewed == 1) continue;

                    logger.LogWarning("AI job lease renewal found the worker was no longer current.");
                    cancelAsStale();
                    return;
                }
                catch (OperationCanceledException) when (heartbeatStopToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    // If PostgreSQL cannot prove that this generation owns a live lease,
                    // stop provider work and let expiry recovery decide the next attempt.
                    logger.LogWarning("AI job lease heartbeat failed. FailureType={FailureType}", exception.GetType().Name);
                    cancelAsStale();
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (heartbeatStopToken.IsCancellationRequested)
        {
            // Normal processing completion or host shutdown.
        }
    }

    private AiJobMultiClipResult? ReadProgress(string? json, AiJobLease lease)
    {
        if (json is null) return resultValidator.CreateEmptyPartial(lease);
        return resultValidator.TryReadPartial(json, lease, out var progress) ? progress : null;
    }

    private async Task<bool> EnsureSourceDurationWithinLimitAsync(
        AiJobLease lease,
        CancellationToken cancellationToken)
    {
        var totalDurationSeconds = await privateNoteJobSource.GetJobSourceDurationSecondsAsync(
            lease.OwnerUserId, lease.PrivateNoteId, lease.OrderedClipIds, cancellationToken);
        if (totalDurationSeconds is null)
        {
            await FailAsync(lease, AiJobFailureCodes.SourceUnavailable, recoverable: false, cancellationToken);
            return false;
        }

        if (!double.IsFinite(totalDurationSeconds.Value) || totalDurationSeconds.Value <= 0 ||
            totalDurationSeconds.Value > resultLimits.Value.MaxSourceDurationSeconds + 0.001)
        {
            logger.LogWarning("AI job source duration exceeded its configured limit. FailureCode={FailureCode}",
                AiJobFailureCodes.SourceDurationExceeded);
            await FailAsync(lease, AiJobFailureCodes.SourceDurationExceeded, recoverable: false, cancellationToken);
            return false;
        }

        return true;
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
        if (await memberships.GetForUserAsync(lease.OwnerUserId, cancellationToken) is null)
        {
            await FailAsync(lease, AiJobFailureCodes.OwnerInactive, recoverable: false, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return false;
        }

        if (!await privateNoteJobSource.LockJobSourceForResultAsync(
                lease.OwnerUserId, lease.PrivateNoteId, lease.OrderedClipIds, cancellationToken))
        {
            await FailAsync(lease, AiJobFailureCodes.SourceUnavailable, recoverable: false, cancellationToken);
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
        if (await memberships.GetForUserAsync(lease.OwnerUserId, cancellationToken) is null)
        {
            await FailAsync(lease, AiJobFailureCodes.OwnerInactive, recoverable: false, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return;
        }

        if (!await privateNoteJobSource.LockJobSourceForResultAsync(
                lease.OwnerUserId, lease.PrivateNoteId, lease.OrderedClipIds, cancellationToken))
        {
            await FailAsync(lease, AiJobFailureCodes.SourceUnavailable, recoverable: false, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return;
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "dictatia"."AIJobs"
            SET "Status" = {AiJobStatuses.Completed},
                "ResultJson" = {completedJson}::jsonb,
                "LeaseOwnerId" = NULL,
                "LeaseExpiresAtUtc" = NULL,
                "NextAttemptAtUtc" = NULL,
                "LastFailureCode" = NULL,
                "LastFailureRecoverable" = FALSE,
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

    private Task<int> FailAsync(
        AiJobLease lease,
        string failureCode,
        bool recoverable,
        CancellationToken cancellationToken)
    {
        var hasAutomaticRetry = recoverable && lease.AttemptNumber < MaximumAutomaticAttempts;
        var backoffSeconds = hasAutomaticRetry ? GetBackoffSeconds(lease.AttemptNumber) : 0;
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "dictatia"."AIJobs"
            SET "Status" = CASE WHEN {hasAutomaticRetry} THEN {AiJobStatuses.Pending} ELSE {AiJobStatuses.Failed} END,
                "NextAttemptAtUtc" = CASE
                    WHEN {hasAutomaticRetry}
                    THEN clock_timestamp() + make_interval(secs => {backoffSeconds}::double precision)
                    ELSE NULL
                END,
                "LastFailureCode" = {failureCode},
                "LastFailureRecoverable" = {recoverable},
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
    }

    private static int GetBackoffSeconds(int attemptNumber) =>
        Math.Min(InitialBackoffSeconds * (1 << Math.Max(0, attemptNumber - 1)), MaximumBackoffSeconds);

    private static void AddParameter(System.Data.Common.DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
