using System.Text;
using System.Text.Json;
using Dictatia.Api.AIProcessing.Application;
using Microsoft.Extensions.Options;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class AiJobResultValidatorTests
{
    [Fact]
    public void Partial_result_keeps_source_order_and_fingerprint_and_rejects_duplicates()
    {
        var lease = CreateLease();
        var validator = CreateValidator();
        var partial = validator.CreateEmptyPartial(lease);

        Assert.True(validator.TryAppendTranscription(
            partial, lease, lease.OrderedClipIds[0], new AiTranscriptionOutput("first", "fake", "model"),
            out var updated, out var json));
        Assert.True(validator.TryReadPartial(json!, lease, out var restored));
        Assert.Equal(lease.SourceFingerprint, restored!.Source.SourceFingerprint);
        Assert.Equal(lease.OrderedClipIds, restored.Source.ClipIds);
        Assert.Equal(lease.OrderedClipIds[0], restored.Transcriptions[0].ClipId);

        var changedFingerprint = restored with
        {
            Source = restored.Source with { SourceFingerprint = new string('b', 64) }
        };
        Assert.False(validator.TryReadPartial(JsonSerializer.Serialize(changedFingerprint), lease, out _));

        var duplicated = restored with
        {
            Transcriptions = [restored.Transcriptions[0], restored.Transcriptions[0]]
        };
        Assert.False(validator.TryReadPartial(JsonSerializer.Serialize(duplicated), lease, out _));
        Assert.NotNull(updated);
    }

    [Fact]
    public void Historical_uppercase_fingerprint_is_recovered_canonically_and_corrupt_partials_are_rejected()
    {
        var lease = CreateLease() with { SourceFingerprint = new string('A', 64) };
        var validator = CreateValidator();
        var empty = validator.CreateEmptyPartial(lease);
        var firstTranscript = new AiJobClipTranscript(lease.OrderedClipIds[0], "saved", "fake", "model");
        var historical = empty with
        {
            Source = empty.Source with { SourceFingerprint = lease.SourceFingerprint },
            Transcriptions = [firstTranscript]
        };
        var historicalJson = JsonSerializer.Serialize(historical);

        Assert.True(validator.TryReadPartial(historicalJson, lease, out var restored));
        Assert.Equal(new string('a', 64), restored!.Source.SourceFingerprint);

        var outOfOrder = historical with
        {
            Transcriptions = [new AiJobClipTranscript(lease.OrderedClipIds[1], "wrong clip", "fake", "model")]
        };
        Assert.False(validator.TryReadPartial(JsonSerializer.Serialize(outOfOrder), lease, out _));

        var incompatibleVersion = historical with { SchemaVersion = 3 };
        Assert.False(validator.TryReadPartial(JsonSerializer.Serialize(incompatibleVersion), lease, out _));
        var incomplete = historical with { Transcriptions = [] };
        Assert.False(validator.TryReadPartial(JsonSerializer.Serialize(incomplete), lease, out _));
        Assert.False(validator.TryReadPartial(historicalJson[..^1], lease, out _));
        Assert.False(validator.TryReadPartial("{", lease, out _));
    }

    [Fact]
    public void Transcription_limits_are_applied_per_clip_and_across_the_job()
    {
        var lease = CreateLease();
        var validator = CreateValidator(maxPerClip: 4, maxTotal: 6);
        var partial = validator.CreateEmptyPartial(lease);

        Assert.False(validator.TryAppendTranscription(
            partial, lease, lease.OrderedClipIds[0], new AiTranscriptionOutput("12345", "fake", "model"),
            out _, out _));

        Assert.True(validator.TryAppendTranscription(
            partial, lease, lease.OrderedClipIds[0], new AiTranscriptionOutput("1234", "fake", "model"),
            out var first, out _));
        Assert.False(validator.TryAppendTranscription(
            first!, lease, lease.OrderedClipIds[1], new AiTranscriptionOutput("123", "fake", "model"),
            out _, out _));
    }

    [Fact]
    public void Transcript_limit_uses_utf8_bytes_for_multibyte_text()
    {
        var lease = CreateLease();
        var validator = CreateValidator(maxPerClip: 4, maxTotal: 8);
        var partial = validator.CreateEmptyPartial(lease);
        const string multibyteTranscript = "é😀";

        Assert.Equal(3, multibyteTranscript.Length);
        Assert.Equal(6, Encoding.UTF8.GetByteCount(multibyteTranscript));
        Assert.False(validator.TryAppendTranscription(
            partial, lease, lease.OrderedClipIds[0], new AiTranscriptionOutput(multibyteTranscript, "fake", "model"),
            out _, out _));

        Assert.True(validator.TryAppendTranscription(
            partial, lease, lease.OrderedClipIds[0], new AiTranscriptionOutput("é", "fake", "model"),
            out _, out _));
    }

    [Fact]
    public void Extraction_requires_the_schema_shape_and_configured_size_limit()
    {
        var lease = CreateLease([Guid.NewGuid()]);
        var validator = CreateValidator(maxExtraction: 256);
        var partial = validator.CreateEmptyPartial(lease);
        Assert.True(validator.TryAppendTranscription(
            partial, lease, lease.OrderedClipIds[0], new AiTranscriptionOutput("text", "fake", "model"),
            out var completePrefix, out _));

        Assert.False(validator.TryComplete(
            completePrefix!, lease, new AiExtractionOutput(" ", [], [], "fake-extraction-v1", "fake", "model"), out _, out _));
        Assert.False(validator.TryComplete(
            completePrefix!, lease, new AiExtractionOutput(new string('x', 200), [], [], "fake-extraction-v1", "fake", "model"), out _, out _));
        Assert.True(validator.TryComplete(
            completePrefix!, lease, new AiExtractionOutput("summary", ["point"], [], "fake-extraction-v1", "fake", "model"),
            out var completed, out var json));
        Assert.Equal(2, completed!.SchemaVersion);
        Assert.Equal(2, completed.Extraction!.SchemaVersion);
        Assert.Equal("fake-extraction-v1", completed.Extraction.PromptVersion);
        Assert.True(Encoding.UTF8.GetByteCount(json!) <= 1_048_576);
    }

    [Fact]
    public void Extraction_v2_requires_typed_items_with_matching_source_evidence_and_certainty()
    {
        var clipId = Guid.NewGuid();
        var lease = CreateLease([clipId]);
        var validator = CreateValidator();
        var partial = validator.CreateEmptyPartial(lease);
        Assert.True(validator.TryAppendTranscription(
            partial, lease, clipId, new AiTranscriptionOutput("Llamar a Ana el viernes para enviar la oferta.", "openai", "gpt-transcribe"),
            out var completePrefix, out _));

        var item = new AiExtractedCommercialItem(
            "PENDING_ACTION", "Enviar la oferta", "enviar la oferta", "EXPLICIT", clipId);
        Assert.True(validator.TryComplete(
            completePrefix!, lease, new AiExtractionOutput("Visita comercial", ["Enviar oferta"], [item], "private-visit-extraction-v1", "openai", "gpt-6-luna"),
            out var completed, out _));
        Assert.Equal(2, completed!.SchemaVersion);
        Assert.Equal(2, completed.Extraction!.SchemaVersion);
        Assert.Equal(item, Assert.Single(completed.Extraction.Items));
        Assert.Equal("private-visit-extraction-v1", completed.Extraction.PromptVersion);

        Assert.False(validator.TryComplete(
            completePrefix!, lease,
            new AiExtractionOutput("Visita comercial", [], [item with { ClipId = Guid.NewGuid() }], "private-visit-extraction-v1", "openai", "gpt-6-luna"), out _, out _));
        Assert.False(validator.TryComplete(
            completePrefix!, lease,
            new AiExtractionOutput("Visita comercial", [], [item with { Evidence = "evidencia inventada" }], "private-visit-extraction-v1", "openai", "gpt-6-luna"), out _, out _));
        Assert.False(validator.TryComplete(
            completePrefix!, lease,
            new AiExtractionOutput("Visita comercial", [], [item with { Kind = "CUSTOMER_ID" }], "private-visit-extraction-v1", "openai", "gpt-6-luna"), out _, out _));
        Assert.False(validator.TryComplete(
            completePrefix!, lease,
            new AiExtractionOutput("Visita comercial", [], [item with { Certainty = "MAYBE" }], "private-visit-extraction-v1", "openai", "gpt-6-luna"), out _, out _));
    }

    [Fact]
    public void Persisted_json_limit_is_checked_before_returning_a_serializable_result()
    {
        var lease = CreateLease([Guid.NewGuid()]);
        var validator = CreateValidator(maxJson: 128);
        var partial = validator.CreateEmptyPartial(lease);

        Assert.False(validator.TryAppendTranscription(
            partial, lease, lease.OrderedClipIds[0], new AiTranscriptionOutput("transcript", "fake", "model"),
            out _, out _));
    }

    private static AiJobResultValidator CreateValidator(
        int maxPerClip = 65_536,
        int maxTotal = 524_288,
        int maxExtraction = 65_536,
        int maxJson = 1_048_576) => new(Options.Create(new Dictatia.Api.AIProcessing.Infrastructure.AiJobResultLimitsOptions
        {
            MaxTranscriptBytesPerClip = maxPerClip,
            MaxTotalTranscriptBytes = maxTotal,
            MaxExtractionBytes = maxExtraction,
            MaxPersistedResultBytes = maxJson
        }));

    private static Dictatia.Api.AIProcessing.Application.AiJobLease CreateLease(IReadOnlyList<Guid>? clipIds = null) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), clipIds ?? [Guid.NewGuid(), Guid.NewGuid()],
            new string('a', 64), Guid.NewGuid(), 1, 1, 1, DateTime.UtcNow.AddMinutes(2));
}
