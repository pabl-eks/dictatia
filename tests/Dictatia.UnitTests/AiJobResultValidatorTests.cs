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

        var historicalV2 = historical with { SchemaVersion = 2, Warnings = null };
        Assert.True(validator.TryReadPartial(JsonSerializer.Serialize(historicalV2), lease, out var restoredV2));
        Assert.Equal(2, restoredV2!.SchemaVersion);

        var incompatibleVersion = historical with { SchemaVersion = 4 };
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
        Assert.Equal(3, completed!.SchemaVersion);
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
        Assert.Equal(3, completed!.SchemaVersion);
        Assert.Equal(2, completed.Extraction!.SchemaVersion);
        Assert.Equal(item, Assert.Single(completed.Extraction.Items));
        Assert.Equal("private-visit-extraction-v1", completed.Extraction.PromptVersion);

        Assert.False(validator.TryComplete(
            completePrefix!, lease,
            new AiExtractionOutput("Visita comercial", [], [item with { ClipId = Guid.NewGuid() }], "private-visit-extraction-v1", "openai", "gpt-6-luna"), out _, out _));
        Assert.True(validator.TryComplete(
            completePrefix!, lease,
            new AiExtractionOutput("Visita comercial", [], [item with { Evidence = "evidencia inventada" }], "private-visit-extraction-v1", "openai", "gpt-6-luna"),
            out var omittedEvidence, out _, out var warningFailureCode, out var warningReason));
        Assert.Null(warningFailureCode);
        Assert.Null(warningReason);
        Assert.Equal([AiJobResultWarningCodes.UnverifiedExtractionItemsOmitted], omittedEvidence!.Warnings);
        Assert.Empty(omittedEvidence.Extraction!.Items);
        Assert.False(validator.TryComplete(
            completePrefix!, lease,
            new AiExtractionOutput("Visita comercial", [], [item with { Kind = "CUSTOMER_ID" }], "private-visit-extraction-v1", "openai", "gpt-6-luna"), out _, out _));
        Assert.False(validator.TryComplete(
            completePrefix!, lease,
            new AiExtractionOutput("Visita comercial", [], [item with { Certainty = "MAYBE" }], "private-visit-extraction-v1", "openai", "gpt-6-luna"), out _, out _));
    }

    [Fact]
    public void Extraction_v3_preserves_items_and_normalizes_invalid_optional_semantics()
    {
        var clipId = Guid.NewGuid();
        const string transcript = "El 5 de noviembre de 2026 visité a Talleres Mengano. Acordamos enviar una oferta el 9 de noviembre de 2026.";
        var lease = CreateLease([clipId]);
        var validator = CreateValidator();
        var partial = validator.CreateEmptyPartial(lease);
        Assert.True(validator.TryAppendTranscription(partial, lease, clipId,
            new AiTranscriptionOutput(transcript, "fake", "fake-model"), out var completePrefix, out _));
        var action = new AiExtractedCommercialItem("PENDING_ACTION", "enviar una oferta",
            "Acordamos enviar una oferta el 9 de noviembre de 2026.", "EXPLICIT", clipId,
            new AiCommercialInterpretation(null, null, "SELF", "AGREED", "DELIVERABLE", null, null));
        var date = new AiExtractedCommercialItem("DATE", "9 de noviembre de 2026",
            "Acordamos enviar una oferta el 9 de noviembre de 2026.", "EXPLICIT", clipId,
            new AiCommercialInterpretation(null, null, "NOT_APPLICABLE", "NOT_APPLICABLE", null, null,
                new AiTemporalInterpretation("ABSOLUTE_DATE", "COMMITMENT", "EXACT", "2026-11-09", null,
                    null, null, null, null, null, null, "NOT_APPLICABLE", 0, null)));
        var output = new AiExtractionOutput("Visit summary", ["Offer agreed"], [action, date],
            "private-visit-extraction-v3", "fake", "fake-model", 3);

        Assert.True(validator.TryComplete(completePrefix!, lease, output, out var completed, out var json));
        Assert.Equal(3, completed!.Extraction!.SchemaVersion);
        Assert.Equal("SELF", completed.Extraction.Items[0].Interpretation!.ActorRole);
        Assert.Equal(0, completed.Extraction.Items[1].Interpretation!.Temporal!.RelatedItemIndex);
        Assert.Contains("\"interpretation\"", json, StringComparison.Ordinal);

        Assert.True(validator.TryComplete(completePrefix!, lease,
            output with { Items = [action, date with { Interpretation = date.Interpretation! with { Temporal = date.Interpretation.Temporal! with { RelatedItemIndex = 2 } } }] },
            out var invalidLinkCompleted, out _, out _, out var invalidLinkReason));
        Assert.Null(invalidLinkReason);
        var unresolvedDate = invalidLinkCompleted!.Extraction!.Items[1].Interpretation!.Temporal!;
        Assert.Equal("UNRESOLVED", unresolvedDate.Target);
        Assert.Null(unresolvedDate.RelatedItemIndex);
        Assert.Equal("9 de noviembre de 2026", invalidLinkCompleted.Extraction.Items[1].Text);

        Assert.True(validator.TryComplete(completePrefix!, lease,
            output with { Items = [action with { Interpretation = action.Interpretation! with { ActorRole = "CRM_OWNER" } }, date] },
            out var invalidInterpretationCompleted, out _, out _, out var invalidInterpretationReason));
        Assert.Null(invalidInterpretationReason);
        Assert.Equal("NOT_APPLICABLE", invalidInterpretationCompleted!.Extraction!.Items[0].Interpretation!.ActorRole);
        Assert.False(validator.TryComplete(completePrefix!, lease,
            output with { Items = [action with { Certainty = "MAYBE" }, date] }, out _, out _));
    }

    [Fact]
    public void Extraction_v3_clears_an_invalid_normalized_date_but_keeps_the_reviewable_source_item()
    {
        const string transcript = "Acordamos enviar la oferta el 9 de noviembre de 2026.";
        var clipId = Guid.NewGuid();
        var lease = CreateLease([clipId]);
        var validator = CreateValidator();
        var partial = validator.CreateEmptyPartial(lease);
        Assert.True(validator.TryAppendTranscription(partial, lease, clipId,
            new AiTranscriptionOutput(transcript, "fake", "fake-model"), out var completePrefix, out _));
        var temporal = new AiTemporalInterpretation("ABSOLUTE_DATE", "COMMITMENT", "EXACT", "2026-02-30",
            null, null, null, null, null, null, null, "NOT_APPLICABLE", null, null);
        var action = new AiExtractedCommercialItem("PENDING_ACTION", "enviar la oferta el 9 de noviembre de 2026",
            transcript, "EXPLICIT", clipId,
            new AiCommercialInterpretation(null, null, "SELF", "AGREED", "DELIVERABLE", null, temporal));
        var output = new AiExtractionOutput("Fictional visit", ["Offer agreed"], [action],
            "private-visit-extraction-v3.2", "fake", "fake-model", 3);

        Assert.True(validator.TryComplete(completePrefix!, lease, output, out var completed, out _, out var failureCode, out var reason));

        Assert.Null(failureCode);
        Assert.Null(reason);
        var persisted = Assert.Single(completed!.Extraction!.Items);
        Assert.Equal(action.Text, persisted.Text);
        Assert.Equal(action.Evidence, persisted.Evidence);
        Assert.Null(persisted.Interpretation!.Temporal!.LocalDate);
    }

    [Fact]
    public void Extraction_v3_keeps_incomplete_relative_temporal_data_for_manual_resolution()
    {
        const string transcript = "Acordamos enviar la oferta mañana.";
        var clipId = Guid.NewGuid();
        var lease = CreateLease([clipId]);
        var validator = CreateValidator();
        var partial = validator.CreateEmptyPartial(lease);
        Assert.True(validator.TryAppendTranscription(partial, lease, clipId,
            new AiTranscriptionOutput(transcript, "fake", "fake-model"), out var completePrefix, out _));
        var temporal = new AiTemporalInterpretation("RELATIVE_DAY", "COMMITMENT", "EXACT", null,
            null, null, null, null, null, null, null, "NOT_APPLICABLE", null, null);
        var action = new AiExtractedCommercialItem("PENDING_ACTION", "enviar la oferta mañana",
            transcript, "UNCERTAIN", clipId,
            new AiCommercialInterpretation(null, null, "SELF", "AGREED", "DELIVERABLE", null, temporal));
        var output = new AiExtractionOutput("Fictional visit", [], [action],
            "private-visit-extraction-v3.2", "fake", "fake-model", 3);

        Assert.True(validator.TryComplete(completePrefix!, lease, output, out var completed, out _, out var failureCode, out var reason));

        Assert.Null(failureCode);
        Assert.Null(reason);
        var persisted = Assert.Single(completed!.Extraction!.Items);
        Assert.Equal(action.Text, persisted.Text);
        Assert.Equal(action.Evidence, persisted.Evidence);
        Assert.Null(persisted.Interpretation!.Temporal!.RelativeOffsetDays);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void Extraction_v3_accepts_a_temporal_reference_nested_on_its_matching_action(int relatedItemIndex)
    {
        const string transcript = "Acordamos enviar la oferta el 9 de noviembre de 2026.";
        var clipId = Guid.NewGuid();
        var lease = CreateLease([clipId]);
        var validator = CreateValidator();
        var partial = validator.CreateEmptyPartial(lease);
        Assert.True(validator.TryAppendTranscription(partial, lease, clipId,
            new AiTranscriptionOutput(transcript, "fake", "fake-model"), out var completePrefix, out _));

        var temporal = new AiTemporalInterpretation("ABSOLUTE_DATE", "COMMITMENT", "EXACT", "2026-11-09",
            null, null, null, null, null, null, null, "NOT_APPLICABLE",
            relatedItemIndex < 0 ? null : relatedItemIndex, null);
        var action = new AiExtractedCommercialItem("PENDING_ACTION", "enviar la oferta el 9 de noviembre de 2026",
            transcript, "EXPLICIT", clipId,
            new AiCommercialInterpretation(null, null, "SELF", "AGREED", "DELIVERABLE", null, temporal));
        var output = new AiExtractionOutput("Fictional visit", [], [action],
            "private-visit-extraction-v3.2", "fake", "fake-model", 3);

        Assert.True(validator.TryComplete(completePrefix!, lease, output, out var completed, out _, out _, out var reason));
        Assert.Null(reason);
        var persistedTemporal = Assert.Single(completed!.Extraction!.Items).Interpretation!.Temporal;
        Assert.NotNull(persistedTemporal);
        Assert.Equal(relatedItemIndex < 0 ? null : relatedItemIndex, persistedTemporal.RelatedItemIndex);

        var invalidSelfLink = action with
        {
            Interpretation = action.Interpretation! with
            {
                Temporal = temporal with { Target = "ACTIVITY", RelatedItemIndex = 0 }
            }
        };
        Assert.True(validator.TryComplete(completePrefix!, lease, output with { Items = [invalidSelfLink] },
            out var normalizedSelfLink, out _, out _, out reason));
        Assert.Null(reason);
        var unresolvedTemporal = Assert.Single(normalizedSelfLink!.Extraction!.Items).Interpretation!.Temporal!;
        Assert.Equal("UNRESOLVED", unresolvedTemporal.Target);
        Assert.Null(unresolvedTemporal.RelatedItemIndex);
    }

    [Fact]
    public void Extraction_v3_preserves_items_when_optional_semantic_interpretation_is_unavailable()
    {
        const string transcript = "I visited the fictional workshop. We agreed to follow up next Friday.";
        var clipId = Guid.NewGuid();
        var lease = CreateLease([clipId]);
        var validator = CreateValidator();
        var partial = validator.CreateEmptyPartial(lease);
        Assert.True(validator.TryAppendTranscription(partial, lease, clipId,
            new AiTranscriptionOutput(transcript, "fake", "fake-model"), out var completePrefix, out _));

        var activity = new AiExtractedCommercialItem(
            "ACTIVITY", "visit", "I visited the fictional workshop.", "INFERRED", clipId, null);
        var unresolvedDate = new AiExtractedCommercialItem(
            "DATE", "next Friday", "We agreed to follow up next Friday.", "UNCERTAIN", clipId,
            new AiCommercialInterpretation(null, null, "NOT_APPLICABLE", "NOT_APPLICABLE", null, null, null));
        var output = new AiExtractionOutput("Fictional visit", [], [activity, unresolvedDate],
            "private-visit-extraction-v3.2", "fake", "fake-model", 3);

        Assert.True(validator.TryComplete(completePrefix!, lease, output,
            out var completed, out var json, out var failureCode, out var failureReason));
        Assert.Null(failureCode);
        Assert.Null(failureReason);
        var persistedExtraction = completed!.Extraction!;
        Assert.Equal("NOT_APPLICABLE", persistedExtraction.Items[0].Interpretation!.ActorRole);
        Assert.Null(persistedExtraction.Items[0].Interpretation!.Temporal);
        Assert.Equal("next Friday", persistedExtraction.Items[1].Text);
        Assert.Null(persistedExtraction.Items[1].Interpretation!.Temporal);

        using var result = JsonDocument.Parse(json!);
        var persistedItems = result.RootElement.GetProperty("extraction").GetProperty("items");
        Assert.True(persistedItems[0].TryGetProperty("interpretation", out var normalizedInterpretation));
        Assert.Equal("NOT_APPLICABLE", normalizedInterpretation.GetProperty("actorRole").GetString());
        Assert.Equal(JsonValueKind.Null, persistedItems[1].GetProperty("interpretation").GetProperty("temporal").ValueKind);
    }

    [Fact]
    public void Extraction_completes_when_unverifiable_evidence_items_are_omitted()
    {
        const string transcript = "A fictional source sentence.";
        var clipId = Guid.NewGuid();
        var lease = CreateLease([clipId]);
        var validator = CreateValidator();
        var partial = validator.CreateEmptyPartial(lease);
        Assert.True(validator.TryAppendTranscription(partial, lease, clipId,
            new AiTranscriptionOutput(transcript, "fake", "fake-model"), out var completePrefix, out _));
        var invalidItem = new AiExtractedCommercialItem(
            "ACTIVITY", "private detail", "private detail absent from transcript", "EXPLICIT", clipId, null);

        Assert.True(validator.TryComplete(completePrefix!, lease,
            new AiExtractionOutput("Fictional summary", [], [invalidItem], "test-v3", "fake", "fake-model", 3),
            out var completed, out var json, out var failureCode, out var failureReason));

        Assert.Null(failureCode);
        Assert.Null(failureReason);
        Assert.Equal([AiJobResultWarningCodes.UnverifiedExtractionItemsOmitted], completed!.Warnings);
        Assert.Empty(completed.Extraction!.Items);
        Assert.Contains("Fictional summary", json!, StringComparison.Ordinal);
        Assert.DoesNotContain("private detail", json!, StringComparison.Ordinal);
    }

    [Fact]
    public void Extraction_omits_unverifiable_items_preserves_dependent_dates_unresolved_and_repairs_surviving_links()
    {
        const string transcript = "Visited Fictional Workshop. Agreed to send a fictional quotation before a week. The second visit is planned for 5 November 2026.";
        var clipId = Guid.NewGuid();
        var lease = CreateLease([clipId]);
        var validator = CreateValidator();
        var partial = validator.CreateEmptyPartial(lease);
        Assert.True(validator.TryAppendTranscription(partial, lease, clipId,
            new AiTranscriptionOutput(transcript, "fake", "fake-model"), out var completePrefix, out _));

        var invalidCustomer = new AiExtractedCommercialItem(
            "CUSTOMER_MENTION", "Fictional Foundry", "Fictional Foundry in an invented location", "EXPLICIT", clipId);
        var activity = new AiExtractedCommercialItem("ACTIVITY", "Visited Fictional Workshop",
            "Visited Fictional Workshop.", "EXPLICIT", clipId,
            new AiCommercialInterpretation("VISIT", "COMPLETED", "NOT_APPLICABLE", "NOT_APPLICABLE", null, null, null));
        var action = new AiExtractedCommercialItem("PENDING_ACTION", "Send a fictional quotation",
            "Agreed to send a fictional quotation before a week.", "EXPLICIT", clipId,
            new AiCommercialInterpretation(null, null, "SELF", "AGREED", "DELIVERABLE", null, null));
        var actionDate = new AiExtractedCommercialItem("DATE", "before a week",
            "Agreed to send a fictional quotation before a week.", "EXPLICIT", clipId,
            new AiCommercialInterpretation(null, null, "NOT_APPLICABLE", "NOT_APPLICABLE", null, null,
                new AiTemporalInterpretation("RELATIVE_DURATION", "COMMITMENT", "BEFORE", null, null,
                    null, 1, "WEEK", null, null, null, "NOT_APPLICABLE", 2, null)));
        var invalidActivity = new AiExtractedCommercialItem("ACTIVITY", "A second visit",
            "A second visit absent from the transcript.", "EXPLICIT", clipId,
            new AiCommercialInterpretation("VISIT", "COMPLETED", "NOT_APPLICABLE", "NOT_APPLICABLE", null, null, null));
        var dependentActivityDate = new AiExtractedCommercialItem("DATE", "5 November 2026",
            "The second visit is planned for 5 November 2026.", "EXPLICIT", clipId,
            new AiCommercialInterpretation(null, null, "NOT_APPLICABLE", "NOT_APPLICABLE", null, null,
                new AiTemporalInterpretation("ABSOLUTE_DATE", "ACTIVITY", "EXACT", "2026-11-05", null,
                    null, null, null, null, null, null, "NOT_APPLICABLE", 4, null)));
        var output = new AiExtractionOutput("Fictional visit", [],
            [invalidCustomer, activity, action, actionDate, invalidActivity, dependentActivityDate],
            "test-v3", "fake", "fake-model", 3);

        Assert.True(validator.TryComplete(completePrefix!, lease, output,
            out var completed, out _, out var failureCode, out var failureReason));

        Assert.Null(failureCode);
        Assert.Null(failureReason);
        Assert.Equal([AiJobResultWarningCodes.UnverifiedExtractionItemsOmitted, AiJobResultWarningCodes.TemporalLinkUnresolved], completed!.Warnings);
        Assert.Equal(["ACTIVITY", "PENDING_ACTION", "DATE", "DATE"], completed.Extraction!.Items.Select(item => item.Kind));
        Assert.Equal(1, completed.Extraction.Items[2].Interpretation!.Temporal!.RelatedItemIndex);
        Assert.Null(completed.Extraction.Items[3].Interpretation!.Temporal!.RelatedItemIndex);
        Assert.Equal("UNRESOLVED", completed.Extraction.Items[3].Interpretation!.Temporal!.Target);
        Assert.Equal(3, completed.SchemaVersion);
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
