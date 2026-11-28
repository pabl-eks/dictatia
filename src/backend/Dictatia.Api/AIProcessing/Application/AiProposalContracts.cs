using System.Text.Json.Serialization;

namespace Dictatia.Api.AIProcessing.Application;

public sealed record AiProposalSourceItem(
    Guid ItemId,
    string Kind,
    string Text,
    string Evidence,
    string Certainty,
    Guid ClipId,
    AiCommercialInterpretation? Interpretation = null);

public sealed record AiProposalTemporalSuggestion(
    Guid SourceItemId,
    string OriginalText,
    string Evidence,
    string Certainty,
    Guid ClipId,
    string? Target,
    Guid? TargetItemId,
    DateOnly? ProposedDateLocal,
    string Interpretation,
    DateOnly? BoundaryDateLocal,
    string? ResolutionBasis,
    string Status,
    string? TemporalKind = null,
    string? Constraint = null,
    string? TimeRole = null,
    int? RelativeAmount = null,
    string? RelativeUnit = null,
    string? Weekday = null,
    string? WeekdayQualifier = null,
    TimeOnly? ProposedLocalTime = null,
    DateOnly? ConfirmedDateLocal = null,
    TimeOnly? ConfirmedLocalTime = null,
    string? WarningCode = null,
    DateOnly? AlternativeDateLocal = null,
    DateOnly? ReferenceDateLocal = null,
    bool ContextualMonthYear = false,
    string? Confidence = null,
    string? DateKind = null,
    string? Explanation = null,
    string? ReferenceSource = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<AiProposalTemporalExplanation>? ExplanationMessages = null);

public sealed record AiProposalTemporalExplanation(string Code, int? Days = null);

public sealed record AiProposalActivityDraft(
    Guid? CustomerId,
    string Title,
    string? Type,
    string? Status,
    DateOnly? ActivityDateLocal,
    TimeOnly? ActivityTimeLocal,
    TimeOnly? ActivityEndTimeLocal,
    string? Notes,
    string? Summary,
    string? Location,
    Guid? ResponsibleUserId,
    IReadOnlyList<Guid> ContactIds,
    string CustomerDecisionState = "UNINITIALIZED",
    Guid? SuggestedCustomerId = null,
    AiProposalNewCustomerDraft? NewCustomer = null,
    IReadOnlyList<Guid>? AcknowledgedDuplicateIds = null,
    string ActivityDateState = "UNINITIALIZED",
    string? ActivityDateSource = null,
    Guid? ActivityDateSourceClipId = null,
    IReadOnlyList<AiProposalContactResolution>? ContactResolutions = null);

public sealed record AiProposalNewCustomerDraft(
    string LegalName,
    string? TradeName = null,
    string? TaxIdentifier = null,
    string TaxCountryCode = "ES",
    string? Email = null,
    string? Phone = null,
    string? Website = null,
    string? Notes = null,
    Guid? CommercialGroupId = null);

public sealed record AiProposalContactResolution(Guid SourceItemId, string Mention, Guid? ContactId, string State);
public sealed record AiProposalCustomerCandidate(Guid CustomerId, string DisplayName, string MatchKind);
public sealed record AiProposalCustomerMentionMatches(Guid SourceItemId, string Mention, string Status, IReadOnlyList<AiProposalCustomerCandidate> Candidates);
public sealed record AiProposalCustomerMatchesResponse(
    IReadOnlyList<AiProposalCustomerMentionMatches> Mentions,
    IReadOnlyList<AiProposalCustomerCandidate> NewCustomerCandidates,
    string NewCustomerMatchStatus);

public sealed record AiProposalCommitmentDraft(
    Guid ItemId,
    Guid SourceItemId,
    bool Selected,
    string Description,
    string Category,
    Guid? AssignedUserId,
    DateOnly? DueDate);

public sealed record AiProposalDraft(
    string TimeZoneId,
    AiProposalActivityDraft Activity,
    IReadOnlyList<AiProposalCommitmentDraft> Commitments,
    IReadOnlyList<AiProposalTemporalSuggestion> TemporalSuggestions);

public sealed record AiProposalConfirmationReceipt(
    Guid ActivityId,
    IReadOnlyList<Guid> CommitmentIds,
    DateTime ConfirmedAtUtc,
    Guid ConfirmedByUserId,
    IReadOnlyList<AiProposalConfirmedTemporalValue>? ConfirmedTemporalValues = null,
    Guid? CustomerId = null);

public sealed record AiProposalConfirmedTemporalValue(
    Guid SourceItemId,
    string Target,
    DateOnly? ConfirmedDateLocal,
    TimeOnly? ConfirmedLocalTime);

public sealed record AiProposalResponse(
    Guid Id,
    Guid AiJobId,
    Guid PrivateNoteId,
    int ProposalSchemaVersion,
    int ResultSchemaVersion,
    int ExtractionSchemaVersion,
    string State,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    DateTime? DiscardedAtUtc,
    DateTime? ConfirmedAtUtc,
    Guid? ConfirmedByUserId,
    IReadOnlyList<AiProposalSourceItem> SourceItems,
    AiProposalDraft Draft,
    AiProposalConfirmationReceipt? Receipt);

public sealed record AiProposalListItem(
    Guid Id,
    Guid AiJobId,
    Guid PrivateNoteId,
    string State,
    string Summary,
    DateTime UpdatedAtUtc);

public sealed record AiProposalListResponse(
    IReadOnlyList<AiProposalListItem> Items,
    int Page,
    int PageSize,
    int Total);

public sealed record AiProposalListQuery(Guid? PrivateNoteId, string? State, int Page, int PageSize);

internal sealed record AiProposalExtractedItem(
    string Kind,
    string Text,
    string Evidence,
    string Certainty,
    Guid ClipId,
    AiCommercialInterpretation? Interpretation = null);

internal sealed record AiProposalSourceSnapshot(
    int ResultSchemaVersion,
    int ExtractionSchemaVersion,
    string Summary,
    IReadOnlyList<string> KeyPoints,
    IReadOnlyList<AiProposalExtractedItem> Items,
    IReadOnlyList<AiJobClipTranscript> Transcriptions);
