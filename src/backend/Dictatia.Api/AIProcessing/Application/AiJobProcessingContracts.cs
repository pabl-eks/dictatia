namespace Dictatia.Api.AIProcessing.Application;

public sealed record AiTranscriptionRequest(Guid PrivateNoteId, IReadOnlyList<Guid> OrderedClipIds);
public sealed record AiTranscriptionOutput(string Transcript, string Provider, string Model);

public interface IAiTranscriptionProvider
{
    Task<AiTranscriptionOutput> TranscribeAsync(AiTranscriptionRequest request, CancellationToken cancellationToken);
}

public sealed record AiExtractionRequest(string Transcript);
public sealed record AiExtractionOutput(string Summary, IReadOnlyList<string> KeyPoints, string Provider, string Model);

public interface IAiExtractionProvider
{
    Task<AiExtractionOutput> ExtractAsync(AiExtractionRequest request, CancellationToken cancellationToken);
}

public sealed record AiJobResultSource(Guid PrivateNoteId, IReadOnlyList<Guid> ClipIds);
public sealed record AiJobResultExtraction(string Summary, IReadOnlyList<string> KeyPoints);
public sealed record AiJobResultProviders(string TranscriptionProvider, string TranscriptionModel, string ExtractionProvider, string ExtractionModel);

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
    Guid WorkerId,
    long Generation,
    DateTime ExpiresAtUtc);
