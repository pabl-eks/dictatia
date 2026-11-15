using System.Text.Json;

namespace Dictatia.Api.AIProcessing.Domain;

public static class AiProposalStates
{
    public const string Draft = "DRAFT";
    public const string Discarded = "DISCARDED";
    public const string Confirmed = "CONFIRMED";
}

public sealed class AiProposal
{
    public const int CurrentSchemaVersion = 2;

    private AiProposal() { }

    public AiProposal(
        Guid ownerUserId,
        Guid aiJobId,
        int resultSchemaVersion,
        int extractionSchemaVersion,
        IReadOnlyList<Guid> sourceItemIds,
        string draftJson,
        string creationIdempotencyKey,
        string creationRequestFingerprint,
        DateTime nowUtc,
        Guid? id = null)
    {
        if (ownerUserId == Guid.Empty) throw new ArgumentException("An owner is required.", nameof(ownerUserId));
        if (aiJobId == Guid.Empty) throw new ArgumentException("A source AI Job is required.", nameof(aiJobId));
        if (resultSchemaVersion is not (1 or 2 or 3)) throw new ArgumentOutOfRangeException(nameof(resultSchemaVersion));
        if (extractionSchemaVersion is not (1 or 2 or 3)) throw new ArgumentOutOfRangeException(nameof(extractionSchemaVersion));
        if (sourceItemIds.Count > 50 || sourceItemIds.Any(itemId => itemId == Guid.Empty) || sourceItemIds.Distinct().Count() != sourceItemIds.Count)
            throw new ArgumentException("Source item IDs must be unique and bounded.", nameof(sourceItemIds));
        if (string.IsNullOrWhiteSpace(draftJson) || EncodingLength(draftJson) > MaxDraftBytes)
            throw new ArgumentException("A bounded proposal draft is required.", nameof(draftJson));
        ValidateIdempotency(creationIdempotencyKey, creationRequestFingerprint);

        var now = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        Id = id ?? Guid.NewGuid();
        OwnerUserId = ownerUserId;
        AiJobId = aiJobId;
        ProposalSchemaVersion = CurrentSchemaVersion;
        ResultSchemaVersion = resultSchemaVersion;
        ExtractionSchemaVersion = extractionSchemaVersion;
        SourceItemIdsJson = JsonSerializer.Serialize(sourceItemIds);
        DraftJson = draftJson;
        State = AiProposalStates.Draft;
        CreationIdempotencyKey = creationIdempotencyKey;
        CreationRequestFingerprint = creationRequestFingerprint;
        CreationIdempotencyExpiresAtUtc = now.AddDays(7);
        CreatedAtUtc = UpdatedAtUtc = now;
        ConcurrencyToken = Guid.NewGuid();
    }

    private const int MaxDraftBytes = 262_144;

    public Guid Id { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public Guid AiJobId { get; private set; }
    public int ProposalSchemaVersion { get; private set; }
    public int ResultSchemaVersion { get; private set; }
    public int ExtractionSchemaVersion { get; private set; }
    public string SourceItemIdsJson { get; private set; } = "[]";
    public string DraftJson { get; private set; } = "{}";
    public string State { get; private set; } = AiProposalStates.Draft;
    public string? CreationIdempotencyKey { get; private set; }
    public string? CreationRequestFingerprint { get; private set; }
    public DateTime? CreationIdempotencyExpiresAtUtc { get; private set; }
    public string? ConfirmationIdempotencyKey { get; private set; }
    public string? ConfirmationRequestFingerprint { get; private set; }
    public string? ConfirmationReceiptJson { get; private set; }
    public DateTime? DiscardedAtUtc { get; private set; }
    public DateTime? ConfirmedAtUtc { get; private set; }
    public Guid? ConfirmedByUserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }
    public Guid ConcurrencyToken { get; private set; }

    public bool ReleaseExpiredCreationIdempotencyKey(DateTime nowUtc)
    {
        if (CreationIdempotencyExpiresAtUtc is null || CreationIdempotencyExpiresAtUtc > nowUtc) return false;
        CreationIdempotencyKey = null;
        CreationRequestFingerprint = null;
        CreationIdempotencyExpiresAtUtc = null;
        return true;
    }

    public void UpdateDraft(string draftJson, DateTime nowUtc)
    {
        if (State != AiProposalStates.Draft) throw new InvalidOperationException("Only a draft proposal can be edited.");
        if (string.IsNullOrWhiteSpace(draftJson) || EncodingLength(draftJson) > MaxDraftBytes)
            throw new ArgumentException("A bounded proposal draft is required.", nameof(draftJson));
        DraftJson = draftJson;
        ProposalSchemaVersion = CurrentSchemaVersion;
        Touch(nowUtc);
    }

    public bool Discard(DateTime nowUtc)
    {
        if (State == AiProposalStates.Discarded) return false;
        if (State != AiProposalStates.Draft) throw new InvalidOperationException("A confirmed proposal is terminal.");
        State = AiProposalStates.Discarded;
        DiscardedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        Touch(nowUtc);
        return true;
    }

    public bool Restore(DateTime nowUtc)
    {
        if (State == AiProposalStates.Draft) return false;
        if (State != AiProposalStates.Discarded) throw new InvalidOperationException("A confirmed proposal cannot be restored.");
        State = AiProposalStates.Draft;
        DiscardedAtUtc = null;
        Touch(nowUtc);
        return true;
    }

    public void Confirm(
        Guid confirmingUserId,
        string idempotencyKey,
        string requestFingerprint,
        string receiptJson,
        DateTime nowUtc)
    {
        if (State != AiProposalStates.Draft) throw new InvalidOperationException("Only a draft proposal can be confirmed.");
        if (confirmingUserId == Guid.Empty) throw new ArgumentException("A confirming user is required.", nameof(confirmingUserId));
        ValidateIdempotency(idempotencyKey, requestFingerprint);
        if (string.IsNullOrWhiteSpace(receiptJson) || EncodingLength(receiptJson) > 16_384)
            throw new ArgumentException("A bounded confirmation receipt is required.", nameof(receiptJson));

        var now = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        State = AiProposalStates.Confirmed;
        ConfirmationIdempotencyKey = idempotencyKey;
        ConfirmationRequestFingerprint = requestFingerprint;
        ConfirmationReceiptJson = receiptJson;
        ConfirmedAtUtc = now;
        ConfirmedByUserId = confirmingUserId;
        Touch(now);
    }

    private void Touch(DateTime nowUtc)
    {
        UpdatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        ConcurrencyToken = Guid.NewGuid();
    }

    private static void ValidateIdempotency(string key, string fingerprint)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length is < 16 or > 128)
            throw new ArgumentException("The idempotency key must contain between 16 and 128 characters.", nameof(key));
        if (fingerprint.Length != 64 || fingerprint.Any(character => !Uri.IsHexDigit(character)))
            throw new ArgumentException("A SHA-256 request fingerprint is required.", nameof(fingerprint));
    }

    private static int EncodingLength(string value) => System.Text.Encoding.UTF8.GetByteCount(value);
}
