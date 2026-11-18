using System.Text.Json.Serialization;
using Dictatia.Api.AIProcessing.Domain;

namespace Dictatia.Api.AIProcessing.Application;

public sealed record AiEphemeralTranscriptionRequest(Stream? Audio, string? ContentType, long ByteLength);
public sealed record AiTranscriptionRequest(
    Guid PrivateNoteId,
    Guid ClipId,
    Stream? Audio = null,
    string? ContentType = null,
    long ByteLength = 0);
public sealed record AiTranscriptionOutput(string Transcript, string Provider, string Model);

public interface IAiTranscriptionProvider
{
    Task<AiTranscriptionOutput> TranscribeAsync(AiTranscriptionRequest request, CancellationToken cancellationToken);
    Task<AiTranscriptionOutput> TranscribeTransientAsync(AiEphemeralTranscriptionRequest request, CancellationToken cancellationToken) =>
        Task.FromException<AiTranscriptionOutput>(new AiProviderException(AiJobFailureCodes.ProviderRequestRejected, recoverable: false));
}

public sealed record AiExtractionRequest(string Transcript);
public sealed record AiExtractedCommercialItem(
    string Kind,
    string Text,
    string Evidence,
    string Certainty,
    Guid ClipId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    AiCommercialInterpretation? Interpretation = null);

public sealed record AiCommercialInterpretation(
    string? ActivityType,
    string? ActivityStatus,
    string ActorRole,
    string ActionIntent,
    string? CommitmentCategory,
    string? CommercialSignal,
    AiTemporalInterpretation? Temporal);

public sealed record AiTemporalInterpretation(
    string Kind,
    string Target,
    string Constraint,
    string? LocalDate,
    string? EndLocalDate,
    int? RelativeOffsetDays,
    int? RelativeAmount,
    string? RelativeUnit,
    string? Weekday,
    string? WeekdayQualifier,
    string? LocalTime,
    string TimeRole,
    int? RelatedItemIndex,
    int? CorroboratingDayOfMonth);
public sealed record AiExtractionOutput(
    string Summary,
    IReadOnlyList<string> KeyPoints,
    IReadOnlyList<AiExtractedCommercialItem> Items,
    string PromptVersion,
    string Provider,
    string Model,
    int ExtractionSchemaVersion = 2);

public sealed class AiProviderException(string failureCode, bool recoverable, Exception? innerException = null)
    : Exception(failureCode, innerException)
{
    public string FailureCode { get; } = failureCode;
    public bool Recoverable { get; } = recoverable;
}

public interface IAiExtractionProvider
{
    Task<AiExtractionOutput> ExtractAsync(AiExtractionRequest request, CancellationToken cancellationToken);
}

public sealed record AiJobResultSource(Guid PrivateNoteId, IReadOnlyList<Guid> ClipIds);
public sealed record AiJobResultExtraction(string Summary, IReadOnlyList<string> KeyPoints);
public sealed record AiJobResultProviders(string TranscriptionProvider, string TranscriptionModel, string ExtractionProvider, string ExtractionModel);

public sealed record AiJobMultiClipSource(Guid PrivateNoteId, IReadOnlyList<Guid> ClipIds, string SourceFingerprint);
public sealed record AiJobClipTranscript(Guid ClipId, string Transcript, string TranscriptionProvider, string TranscriptionModel);
public static class AiJobResultWarningCodes
{
    public const string UnverifiedExtractionItemsOmitted = "unverified_extraction_items_omitted";
    public const string TemporalLinkUnresolved = "temporal_link_unresolved";
}

public sealed record AiJobStructuredExtraction(
    int SchemaVersion,
    string Summary,
    IReadOnlyList<string> KeyPoints,
    IReadOnlyList<AiExtractedCommercialItem> Items,
    string PromptVersion,
    string Provider,
    string Model);
public sealed record AiJobMultiClipResult(
    int SchemaVersion,
    AiJobMultiClipSource Source,
    string Status,
    IReadOnlyList<AiJobClipTranscript> Transcriptions,
    AiJobStructuredExtraction? Extraction,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? Warnings = null);

public sealed record AiJobResult(
    int SchemaVersion,
    AiJobResultSource Source,
    string Status,
    string Transcript,
    AiJobResultExtraction Extraction,
    AiJobResultProviders Providers);

public sealed record AiJobLease(
    Guid JobId,
    Guid OwnerUserId,
    Guid PrivateNoteId,
    IReadOnlyList<Guid> OrderedClipIds,
    string SourceFingerprint,
    Guid WorkerId,
    long ExecutionNumber,
    int AttemptNumber,
    long Generation,
    DateTime ExpiresAtUtc);
