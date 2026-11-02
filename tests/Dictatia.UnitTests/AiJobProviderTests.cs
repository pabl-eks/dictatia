using Dictatia.Api.AIProcessing.Application;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class AiJobProviderTests
{
    [Fact]
    public async Task Fake_providers_return_reproducible_outputs_without_using_private_source_content()
    {
        var transcriptionProvider = new FakeAiTranscriptionProvider();
        var extractionProvider = new FakeAiExtractionProvider();
        var source = new AiTranscriptionRequest(Guid.NewGuid(), [Guid.NewGuid(), Guid.NewGuid()]);

        var firstTranscription = await transcriptionProvider.TranscribeAsync(source, CancellationToken.None);
        var secondTranscription = await transcriptionProvider.TranscribeAsync(source, CancellationToken.None);
        var firstExtraction = await extractionProvider.ExtractAsync(
            new AiExtractionRequest(firstTranscription.Transcript), CancellationToken.None);
        var secondExtraction = await extractionProvider.ExtractAsync(
            new AiExtractionRequest(secondTranscription.Transcript), CancellationToken.None);

        Assert.Equal(firstTranscription, secondTranscription);
        Assert.Equal(firstExtraction, secondExtraction);
        Assert.Equal("Deterministic simulated transcription.", firstTranscription.Transcript);
        Assert.Equal("Deterministic simulated extraction.", firstExtraction.Summary);
        Assert.Equal("fake", firstTranscription.Provider);
        Assert.Equal("deterministic-v1", firstTranscription.Model);
        Assert.Empty(firstExtraction.KeyPoints);
    }
}
