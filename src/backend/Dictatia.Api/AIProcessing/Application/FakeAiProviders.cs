namespace Dictatia.Api.AIProcessing.Application;

public sealed class FakeAiTranscriptionProvider : IAiTranscriptionProvider
{
    public Task<AiTranscriptionOutput> TranscribeAsync(AiTranscriptionRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new AiTranscriptionOutput(
            $"Deterministic simulated transcription for clip {request.ClipId:D}.",
            "fake",
            "deterministic-v1"));
    }
    public Task<AiTranscriptionOutput> TranscribeTransientAsync(AiEphemeralTranscriptionRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new AiTranscriptionOutput("Deterministic simulated voice query.", "fake", "deterministic-v1"));
    }
}

public sealed class FakeAiExtractionProvider : IAiExtractionProvider
{
    public Task<AiExtractionOutput> ExtractAsync(AiExtractionRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new AiExtractionOutput(
            "Deterministic simulated extraction.",
            Array.Empty<string>(),
            Array.Empty<AiExtractedCommercialItem>(),
            "fake-extraction-v1",
            "fake",
            "deterministic-v1"));
    }
}
