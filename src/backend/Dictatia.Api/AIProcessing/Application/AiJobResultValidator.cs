using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dictatia.Api.AIProcessing.Infrastructure;
using Dictatia.Api.AIProcessing.Domain;
using Microsoft.Extensions.Options;

namespace Dictatia.Api.AIProcessing.Application;

public sealed class AiJobResultValidator(IOptions<AiJobResultLimitsOptions> options)
{
    private const int ResultDocumentSchemaVersion = 2;
    private const int CurrentExtractionSchemaVersion = 2;
    private static readonly HashSet<string> ExtractedItemKinds = new(StringComparer.Ordinal)
    {
        "CUSTOMER_MENTION", "CONTACT_MENTION", "VISIT_PURPOSE", "CUSTOMER_NEED", "PRODUCT_MENTION",
        "COMPETITOR_MENTION", "ACTIVITY", "PENDING_ACTION", "COMMITMENT", "DATE", "FOLLOW_UP"
    };
    private static readonly HashSet<string> ExtractionCertainties = new(StringComparer.Ordinal)
    {
        "EXPLICIT", "UNCERTAIN"
    };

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
        null);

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
        TryComplete(current, lease, output, out completed, out serialized, out _);

    public bool TryComplete(
        AiJobMultiClipResult current,
        AiJobLease lease,
        AiExtractionOutput? output,
        out AiJobMultiClipResult? completed,
        out string? serialized,
        out string? failureCode)
    {
        completed = null;
        serialized = null;
        failureCode = AiJobFailureCodes.ProviderOutputInvalid;
        var items = output?.Items;
        if (!IsValidPartial(current, lease, requireTranscription: true) ||
            current.Transcriptions.Count != lease.OrderedClipIds.Count ||
            output is null || string.IsNullOrWhiteSpace(output.Summary) || output.Summary.Length > 4_000 ||
            output.KeyPoints is null || output.KeyPoints.Count > 50 ||
            output.KeyPoints.Any(point => string.IsNullOrWhiteSpace(point) || point.Length > 2_000) ||
            items is null || items.Count > 50 || items.Any(item => !IsValidExtractedItem(item, current.Transcriptions)) ||
            !IsValidProviderMetadata(output.PromptVersion) ||
            !IsValidProviderMetadata(output.Provider) || !IsValidProviderMetadata(output.Model))
            return false;

        var extraction = new AiJobStructuredExtraction(
            CurrentExtractionSchemaVersion,
            output.Summary,
            output.KeyPoints.ToArray(),
            items.ToArray(),
            output.PromptVersion,
            output.Provider,
            output.Model);
        if (Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(extraction, ResultJsonOptions)) > limits.MaxExtractionBytes)
        {
            failureCode = AiJobFailureCodes.ResultTooLarge;
            return false;
        }

        var candidate = current with { Status = "COMPLETED", Extraction = extraction };
        if (!TrySerializeWithinLimit(candidate, out serialized))
        {
            failureCode = AiJobFailureCodes.ResultTooLarge;
            return false;
        }

        completed = candidate;
        failureCode = null;
        return true;
    }

    private bool IsValidPartial(AiJobMultiClipResult result, AiJobLease lease, bool requireTranscription)
    {
        if (result.SchemaVersion != ResultDocumentSchemaVersion || result.Status != "PARTIAL" || result.Extraction is not null ||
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

    private static bool IsValidExtractedItem(
        AiExtractedCommercialItem? item,
        IReadOnlyList<AiJobClipTranscript> transcriptions)
    {
        if (item is null || !ExtractedItemKinds.Contains(item.Kind) ||
            !ExtractionCertainties.Contains(item.Certainty) || item.ClipId == Guid.Empty ||
            string.IsNullOrWhiteSpace(item.Text) || item.Text.Length > 2_000 ||
            string.IsNullOrWhiteSpace(item.Evidence) || item.Evidence.Length > 1_000)
            return false;

        var source = transcriptions.SingleOrDefault(transcription => transcription.ClipId == item.ClipId);
        return source is not null && source.Transcript.Contains(item.Evidence, StringComparison.Ordinal);
    }
}
