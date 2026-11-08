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
    TimeOnly? ConfirmedLocalTime = null);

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
    IReadOnlyList<Guid> ContactIds);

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
    IReadOnlyList<AiProposalConfirmedTemporalValue>? ConfirmedTemporalValues = null);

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
