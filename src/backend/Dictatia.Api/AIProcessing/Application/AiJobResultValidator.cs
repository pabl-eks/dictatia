using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dictatia.Api.AIProcessing.Infrastructure;
using Dictatia.Api.AIProcessing.Domain;
using Microsoft.Extensions.Options;

namespace Dictatia.Api.AIProcessing.Application;

public sealed class AiJobResultValidator(IOptions<AiJobResultLimitsOptions> options)
{
    private const int ResultDocumentSchemaVersion = 3;
    private const int PreviousResultDocumentSchemaVersion = 2;

    private static readonly JsonSerializerOptions ResultJsonOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private readonly AiJobResultLimitsOptions limits = options.Value;

    public AiJobMultiClipResult CreateEmptyPartial(AiJobLease lease) => new(
        ResultDocumentSchemaVersion,
        new AiJobMultiClipSource(
            lease.PrivateNoteId,
            lease.OrderedClipIds.ToArray(),
            AiJobSourceFingerprint.ToCanonicalHex(lease.SourceFingerprint)),
        "PARTIAL",
        Array.Empty<AiJobClipTranscript>(),
        null,
        Array.Empty<string>());

    public bool TryReadPartial(string json, AiJobLease lease, out AiJobMultiClipResult? result)
    {
        result = null;
        if (!FitsPersistedResult(json)) return false;

        try
        {
            var parsed = JsonSerializer.Deserialize<AiJobMultiClipResult>(json, ResultJsonOptions);
            if (parsed is null || !IsValidPartial(parsed, lease, requireTranscription: true))
                return false;

            result = parsed with
            {
                Source = parsed.Source! with
                {
                    SourceFingerprint = AiJobSourceFingerprint.ToCanonicalHex(parsed.Source!.SourceFingerprint)
                }
            };
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public bool TryAppendTranscription(
        AiJobMultiClipResult current,
        AiJobLease lease,
        Guid clipId,
        AiTranscriptionOutput? output,
        out AiJobMultiClipResult? updated,
        out string? serialized) =>
        TryAppendTranscription(current, lease, clipId, output, out updated, out serialized, out _);

    public bool TryAppendTranscription(
        AiJobMultiClipResult current,
        AiJobLease lease,
        Guid clipId,
        AiTranscriptionOutput? output,
        out AiJobMultiClipResult? updated,
        out string? serialized,
        out string? failureCode)
    {
        updated = null;
        serialized = null;
        failureCode = AiJobFailureCodes.ProviderOutputInvalid;
        if (!IsValidPartial(current, lease, requireTranscription: false) ||
            current.Transcriptions.Count >= lease.OrderedClipIds.Count ||
            lease.OrderedClipIds[current.Transcriptions.Count] != clipId ||
            output is null || output.Transcript is null ||
            !IsValidProviderMetadata(output.Provider) || !IsValidProviderMetadata(output.Model))
            return false;

        var transcriptBytes = Encoding.UTF8.GetByteCount(output.Transcript);
        if (transcriptBytes > limits.MaxTranscriptBytesPerClip)
        {
            failureCode = AiJobFailureCodes.ResultTooLarge;
            return false;
        }

        var totalTranscriptBytes = current.Transcriptions.Sum(item => Encoding.UTF8.GetByteCount(item.Transcript));
        if (totalTranscriptBytes + transcriptBytes > limits.MaxTotalTranscriptBytes)
        {
            failureCode = AiJobFailureCodes.ResultTooLarge;
            return false;
        }

        var candidate = current with
        {
            Status = "PARTIAL",
            Transcriptions = current.Transcriptions
                .Append(new AiJobClipTranscript(clipId, output.Transcript, output.Provider, output.Model))
                .ToArray(),
            Extraction = null
        };
        if (!TrySerializeWithinLimit(candidate, out serialized))
        {
            failureCode = AiJobFailureCodes.ResultTooLarge;
            return false;
        }

        updated = candidate;
        failureCode = null;
        return true;
    }

    public bool TryComplete(
        AiJobMultiClipResult current,
        AiJobLease lease,
        AiExtractionOutput? output,
        out AiJobMultiClipResult? completed,
        out string? serialized) =>
        TryComplete(current, lease, output, out completed, out serialized, out _, out _);

    public bool TryComplete(
        AiJobMultiClipResult current,
        AiJobLease lease,
        AiExtractionOutput? output,
        out AiJobMultiClipResult? completed,
        out string? serialized,
        out string? failureCode) =>
        TryComplete(current, lease, output, out completed, out serialized, out failureCode, out _);

    public bool TryComplete(
        AiJobMultiClipResult current,
        AiJobLease lease,
        AiExtractionOutput? output,
        out AiJobMultiClipResult? completed,
        out string? serialized,
        out string? failureCode,
        out string? validationFailureReason)
    {
        completed = null;
        serialized = null;
        failureCode = AiJobFailureCodes.ProviderOutputInvalid;
        validationFailureReason = null;
        var items = output?.Items;
        if (!IsValidPartial(current, lease, requireTranscription: true))
        {
            validationFailureReason = "partial_result_invalid";
            return false;
        }
        if (current.Transcriptions.Count != lease.OrderedClipIds.Count)
        {
            validationFailureReason = "transcription_count_mismatch";
            return false;
        }
        if (output is null || string.IsNullOrWhiteSpace(output.Summary) || output.Summary.Length > 4_000 ||
            output.KeyPoints is null || output.KeyPoints.Count > 50 ||
            output.KeyPoints.Any(point => string.IsNullOrWhiteSpace(point) || point.Length > 2_000))
        {
            validationFailureReason = "extraction_fields_invalid";
            return false;
        }
        items = RemoveUnverifiableItems(items, current.Transcriptions, out var omittedUnverifiableItems, out var detachedLinks);
        items = AiExtractionSchemaValidator.NormalizeOptionalV3Semantics(output.ExtractionSchemaVersion, items, out var unresolvedLinks);
        if (!AiExtractionSchemaValidator.IsValidItems(
                output.ExtractionSchemaVersion, items, current.Transcriptions, out validationFailureReason))
            return false;
        if (!IsValidProviderMetadata(output.PromptVersion) ||
            !IsValidProviderMetadata(output.Provider) || !IsValidProviderMetadata(output.Model))
        {
            validationFailureReason = "provider_metadata_invalid";
            return false;
        }

        var persistedItems = output.ExtractionSchemaVersion == 3
            ? items!.Select(item => item with { Interpretation = item.Interpretation ?? NoSemanticInterpretation() }).ToArray()
            : items!.ToArray();
        var extraction = new AiJobStructuredExtraction(
            output.ExtractionSchemaVersion,
            output.Summary,
            output.KeyPoints.ToArray(),
            persistedItems,
            output.PromptVersion,
            output.Provider,
            output.Model);
        if (Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(extraction, ResultJsonOptions)) > limits.MaxExtractionBytes)
        {
            failureCode = AiJobFailureCodes.ResultTooLarge;
            validationFailureReason = "extraction_json_exceeds_limit";
            return false;
        }

        var warnings = new List<string>();
        if (omittedUnverifiableItems) warnings.Add(AiJobResultWarningCodes.UnverifiedExtractionItemsOmitted);
        if (unresolvedLinks || detachedLinks) warnings.Add(AiJobResultWarningCodes.TemporalLinkUnresolved);
        var candidate = current with
        {
            SchemaVersion = ResultDocumentSchemaVersion,
            Status = "COMPLETED",
            Extraction = extraction,
            Warnings = warnings
        };
        if (!TrySerializeWithinLimit(candidate, out serialized))
        {
            failureCode = AiJobFailureCodes.ResultTooLarge;
            validationFailureReason = "persisted_result_exceeds_limit";
            return false;
        }

        completed = candidate;
        failureCode = null;
        validationFailureReason = null;
        return true;
    }

    private bool IsValidPartial(AiJobMultiClipResult result, AiJobLease lease, bool requireTranscription)
    {
        if (result.SchemaVersion is not (PreviousResultDocumentSchemaVersion or ResultDocumentSchemaVersion) ||
            result.Status != "PARTIAL" || result.Extraction is not null ||
            (result.SchemaVersion == PreviousResultDocumentSchemaVersion && result.Warnings is not null) ||
            (result.SchemaVersion == ResultDocumentSchemaVersion && (result.Warnings is null || result.Warnings.Count != 0)) ||
            result.Source is null || result.Source.PrivateNoteId != lease.PrivateNoteId ||
            !AiJobSourceFingerprint.Matches(result.Source.SourceFingerprint, lease.SourceFingerprint) ||
            result.Source.ClipIds is null ||
            !result.Source.ClipIds.SequenceEqual(lease.OrderedClipIds) ||
            result.Transcriptions is null || result.Transcriptions.Count > lease.OrderedClipIds.Count ||
            (requireTranscription && result.Transcriptions.Count == 0))
            return false;

        if (result.Transcriptions.Any(item => item is null) ||
            !lease.OrderedClipIds.Take(result.Transcriptions.Count)
                .SequenceEqual(result.Transcriptions.Select(item => item.ClipId)))
            return false;

        long totalTranscriptBytes = 0;
        foreach (var transcription in result.Transcriptions)
        {
            if (transcription.Transcript is null ||
                !IsValidProviderMetadata(transcription.TranscriptionProvider) ||
                !IsValidProviderMetadata(transcription.TranscriptionModel))
                return false;

            var transcriptBytes = Encoding.UTF8.GetByteCount(transcription.Transcript);
            if (transcriptBytes > limits.MaxTranscriptBytesPerClip) return false;
            totalTranscriptBytes += transcriptBytes;
        }

        return totalTranscriptBytes <= limits.MaxTotalTranscriptBytes;
    }

    private static IReadOnlyList<AiExtractedCommercialItem>? RemoveUnverifiableItems(
        IReadOnlyList<AiExtractedCommercialItem>? items,
        IReadOnlyList<AiJobClipTranscript> transcriptions,
        out bool omittedItems,
        out bool detachedLinks)
    {
        omittedItems = false;
        detachedLinks = false;
        if (items is null || items.Count == 0) return items;

        var transcriptsByClip = transcriptions.ToDictionary(item => item.ClipId, item => item.Transcript);
        var keep = new bool[items.Count];
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            if (item is null || !transcriptsByClip.TryGetValue(item.ClipId, out var transcript))
            {
                // Preserve malformed or unknown-clip items for the structural validator to reject.
                keep[index] = true;
                continue;
            }

            keep[index] = !string.IsNullOrWhiteSpace(item.Evidence) &&
                transcript.Contains(item.Evidence, StringComparison.Ordinal);
        }

        omittedItems = keep.Any(value => !value);
        if (!omittedItems) return items;

        var remappedIndexes = new int[items.Count];
        var nextIndex = 0;
        for (var index = 0; index < items.Count; index++)
            remappedIndexes[index] = keep[index] ? nextIndex++ : -1;

        var retained = new List<AiExtractedCommercialItem>(nextIndex);
        for (var index = 0; index < items.Count; index++)
        {
            if (!keep[index] || items[index] is not { } item) continue;
            if (item.Interpretation?.Temporal is { RelatedItemIndex: { } removedIndex } reference &&
                removedIndex >= 0 && removedIndex < keep.Length && !keep[removedIndex])
            {
                detachedLinks = true;
                item = item with { Interpretation = item.Interpretation with { Temporal = reference with { Target = "UNRESOLVED", RelatedItemIndex = null } } };
            }
            if (item.Interpretation?.Temporal?.RelatedItemIndex is { } relatedIndex &&
                relatedIndex >= 0 && relatedIndex < remappedIndexes.Length && remappedIndexes[relatedIndex] >= 0)
            {
                item = item with
                {
                    Interpretation = item.Interpretation with
                    {
                        Temporal = item.Interpretation.Temporal with
                        {
                            RelatedItemIndex = remappedIndexes[relatedIndex]
                        }
                    }
                };
            }
            retained.Add(item);
        }

        return retained;
    }

    private bool TrySerializeWithinLimit(AiJobMultiClipResult result, out string? serialized)
    {
        serialized = JsonSerializer.Serialize(result, ResultJsonOptions);
        if (FitsPersistedResult(serialized)) return true;
        serialized = null;
        return false;
    }

    private bool FitsPersistedResult(string json) =>
        Encoding.UTF8.GetByteCount(json) <= limits.MaxPersistedResultBytes;

    private static bool IsValidProviderMetadata(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 128 && Encoding.UTF8.GetByteCount(value) <= 512;

    private static AiCommercialInterpretation NoSemanticInterpretation() => new(
        null, null, "NOT_APPLICABLE", "NOT_APPLICABLE", null, null, null);

}
