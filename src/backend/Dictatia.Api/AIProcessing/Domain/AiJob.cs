namespace Dictatia.Api.AIProcessing.Domain;

public static class AiJobStatuses
{
    public const string Pending = "PENDING";
    public const string Processing = "PROCESSING";
    public const string Completed = "COMPLETED";
    public const string Failed = "FAILED";
}

public static class AiJobFailureCodes
{
    public const string ProviderFailure = "provider_failure";
    public const string ProviderTimeout = "provider_timeout";
    public const string ProviderRateLimited = "provider_rate_limited";
    public const string ProviderAuthenticationFailed = "provider_authentication_failed";
    public const string ProviderRequestRejected = "provider_request_rejected";
    public const string ProviderAudioLimitExceeded = "provider_audio_limit_exceeded";
    public const string WorkerInterrupted = "worker_interrupted";
    public const string SourceUnavailable = "source_unavailable";
    public const string SourceDurationExceeded = "ai_job_source_duration_exceeded";
    public const string SourceIncompatible = "source_incompatible";
    public const string OwnerInactive = "owner_inactive";
    public const string PartialResultInvalid = "partial_result_invalid";
    public const string ProviderOutputInvalid = "provider_output_invalid";
    public const string ResultTooLarge = "result_too_large";
}

public static class AiJobConflictCodes
{
    public const string SourceAlreadyProcessing = "ai_job_source_already_processing";
}

public sealed class AiJob
{
    private AiJob() { }

    public AiJob(
        Guid ownerUserId,
        Guid privateNoteId,
        IReadOnlyList<Guid> sourceClipIds,
        string sourceFingerprint,
        string creationIdempotencyKey,
        string creationRequestFingerprint,
        DateTime nowUtc,
        Guid? id = null)
    {
        if (ownerUserId == Guid.Empty) throw new ArgumentException("An owner is required.", nameof(ownerUserId));
        if (privateNoteId == Guid.Empty) throw new ArgumentException("A private note is required.", nameof(privateNoteId));
        if (sourceClipIds.Count is < 1 or > 12 || sourceClipIds.Any(clipId => clipId == Guid.Empty) || sourceClipIds.Distinct().Count() != sourceClipIds.Count)
            throw new ArgumentException("One to twelve unique source clips are required.", nameof(sourceClipIds));
        if (sourceFingerprint.Length != 64) throw new ArgumentException("A SHA-256 source fingerprint is required.", nameof(sourceFingerprint));
        if (creationRequestFingerprint.Length != 64) throw new ArgumentException("A SHA-256 request fingerprint is required.", nameof(creationRequestFingerprint));
        if (string.IsNullOrWhiteSpace(creationIdempotencyKey) || creationIdempotencyKey.Length is < 16 or > 128)
            throw new ArgumentException("The idempotency key must contain between 16 and 128 characters.", nameof(creationIdempotencyKey));

        var now = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        Id = id ?? Guid.NewGuid();
        OwnerUserId = ownerUserId;
        PrivateNoteId = privateNoteId;
        SourceClipIds = sourceClipIds.ToArray();
        SourceFingerprint = sourceFingerprint;
        Status = AiJobStatuses.Pending;
        ExecutionNumber = 1;
        CreationIdempotencyKey = creationIdempotencyKey;
        CreationRequestFingerprint = creationRequestFingerprint;
        CreationIdempotencyExpiresAtUtc = now.AddDays(7);
        CreatedAtUtc = UpdatedAtUtc = now;
    }

    public Guid Id { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public Guid PrivateNoteId { get; private set; }
    public Guid[] SourceClipIds { get; private set; } = [];
    public string SourceFingerprint { get; private set; } = string.Empty;
    public string Status { get; private set; } = AiJobStatuses.Pending;
    public long ExecutionNumber { get; private set; } = 1;
    public int AutomaticAttemptsInExecution { get; private set; }
    public long TotalAutomaticAttempts { get; private set; }
    public DateTime? NextAttemptAtUtc { get; private set; }
    public string? LastFailureCode { get; private set; }
    public bool LastFailureRecoverable { get; private set; }
    public string? CreationIdempotencyKey { get; private set; }
    public string? CreationRequestFingerprint { get; private set; }
    public DateTime? CreationIdempotencyExpiresAtUtc { get; private set; }
    public Guid? LeaseOwnerId { get; private set; }
    public DateTime? LeaseExpiresAtUtc { get; private set; }
    public long LeaseGeneration { get; private set; }
    public string? ResultJson { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    public bool ReleaseExpiredIdempotencyKey(DateTime nowUtc)
    {
        if (CreationIdempotencyExpiresAtUtc is null || CreationIdempotencyExpiresAtUtc > nowUtc) return false;
        CreationIdempotencyKey = null;
        CreationRequestFingerprint = null;
        CreationIdempotencyExpiresAtUtc = null;
        return true;
    }
}
