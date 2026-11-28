namespace Dictatia.Api.AssistantQueries.Application;

public enum AssistantQueryIntent
{
    CAPABILITY_DISCOVERY,
    PENDING_COMMITMENTS,
    RECENT_VISITS,
    RECENT_CALLS,
    RECENT_ACTIVITIES,
    UPCOMING_ACTIVITIES,
    CUSTOMER_LAST_VISIT,
    CUSTOMER_LAST_CALL,
    CUSTOMER_ACTIVITY_GAPS,
    RECORD_INSTRUCTION,
    UNSUPPORTED,
    AMBIGUOUS
}

public enum AssistantQueryContinuity
{
    NEW_QUERY,
    REFINEMENT,
    AMBIGUOUS
}

public enum AssistantQueryScope
{
    PERSONAL,
    TEAM
}

public enum AssistantQueryActivityType
{
    VISIT,
    CALL
}

public enum AssistantQueryScopeAction
{
    SET,
    PRESERVE
}

public enum AssistantQueryOverdueAction
{
    SET,
    PRESERVE
}

public enum AssistantQueryActivityAction
{
    SET,
    PRESERVE
}

public enum AssistantQueryCustomerFilterAction
{
    NONE,
    PRESERVE,
    SET_NAME,
    SET_REFERENCE,
    CLEAR
}

public enum AssistantQueryTemporalKind
{
    NONE,
    CLEAR,
    CALENDAR_PERIOD,
    ROLLING_WINDOW,
    ABSOLUTE_RANGE,
    RELATIVE_POINT,
    MODIFY_PREVIOUS,
    AMBIGUOUS
}

public enum AssistantQuerySortOrder { DEFAULT, ASC, DESC }

internal static class AssistantQueryLimits
{
    public const int MaximumResults = 25;
    public const int MaximumItemTitleLength = 300;
    public const int MaximumTitleLength = 120;
    public const int MaximumTitleTerms = 6;
    public static string[] TitleTerms(string? search) =>
        search?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) ?? [];
}

public enum AssistantQueryTemporalUnit
{
    DAY,
    WEEK,
    MONTH,
    QUARTER,
    YEAR
}

public enum AssistantQueryTemporalDirection
{
    CURRENT,
    PAST,
    FUTURE,
    PREVIOUS,
    NEXT
}

public enum AssistantQueryTemporalOperation
{
    EXPAND,
    SHRINK,
    SHIFT,
    EXPAND_BY,
    SHRINK_BY,
    SET_END
}

public enum AssistantQueryTemporalEdge
{
    START,
    END,
    BOTH
}

public enum AssistantQueryRangeKind
{
    NONE,
    CALENDAR_PERIOD,
    ROLLING_WINDOW,
    ABSOLUTE_RANGE,
    RELATIVE_POINT,
    MODIFIED_RANGE
}

public sealed record AssistantQueryCustomerReference(int Ordinal, Guid CustomerId);

public sealed record AssistantQueryExchangeSummary(
    AssistantQueryIntent Intent, AssistantQueryScope Scope, int Total, bool HasMore, bool OverdueOnly);

public sealed record AssistantQueryTemporalIntent(
    AssistantQueryTemporalKind Kind,
    AssistantQueryTemporalDirection? Direction = null,
    AssistantQueryTemporalUnit? Unit = null,
    int? Amount = null,
    DateOnly? FromDate = null,
    DateOnly? ToDate = null,
    AssistantQueryTemporalOperation? Operation = null,
    AssistantQueryTemporalEdge? Edge = null);

/// <summary>Small, untrusted follow-up context. CRM identifiers are never sent to the intent provider.</summary>
public sealed record AssistantQueryConversationContext(
    AssistantQueryIntent Intent,
    AssistantQueryScope Scope,
    DateOnly? FromDate,
    DateOnly? ToDate,
    AssistantQueryActivityType? ActivityType,
    IReadOnlyList<AssistantQueryCustomerReference> CustomerReferences,
    bool OverdueOnly = false,
    Guid? CustomerFilterId = null,
    AssistantQueryRangeKind RangeKind = AssistantQueryRangeKind.NONE,
    AssistantQueryTemporalDirection? RangeDirection = null,
    AssistantQueryTemporalUnit? RangeUnit = null,
    int? RangeAmount = null,
    IReadOnlyList<AssistantQueryExchangeSummary>? RecentExchanges = null,
    AssistantQueryConversationContext? PendingCustomerSelection = null,
    bool UnrestrictedPeriod = false,
    string? TitleSearch = null,
    int? ResultLimit = null,
    AssistantQuerySortOrder? SortOrder = null);

public sealed record AssistantQueryInterpretation(
    AssistantQueryIntent Intent,
    AssistantQueryScope Scope,
    int? LookbackDays = null,
    string? CustomerName = null,
    bool OverdueOnly = false,
    AssistantQueryActivityType? ActivityType = null,
    int? CustomerReferenceOrdinal = null,
    Guid? ResolvedCustomerId = null,
    AssistantQueryContinuity Continuity = AssistantQueryContinuity.NEW_QUERY,
    AssistantQueryScopeAction ScopeAction = AssistantQueryScopeAction.SET,
    AssistantQueryOverdueAction OverdueAction = AssistantQueryOverdueAction.SET,
    AssistantQueryActivityAction ActivityAction = AssistantQueryActivityAction.SET,
    AssistantQueryCustomerFilterAction CustomerFilterAction = AssistantQueryCustomerFilterAction.NONE,
    AssistantQueryTemporalIntent? Temporal = null,
    string? TitleSearch = null,
    int? ResultLimit = null,
    AssistantQuerySortOrder? SortOrder = null);

public interface IAssistantQueryIntentInterpreter
{
    Task<AssistantQueryInterpretation> InterpretAsync(string queryText, CancellationToken cancellationToken);

    Task<AssistantQueryInterpretation> InterpretAsync(string queryText, AssistantQueryConversationContext? conversationContext, CancellationToken cancellationToken) =>
        InterpretAsync(queryText, cancellationToken);

    Task<AssistantQueryInterpretation> InterpretAsync(string queryText, AssistantQueryConversationContext? conversationContext,
        string correlationId, CancellationToken cancellationToken) => InterpretAsync(queryText, conversationContext, cancellationToken);
}

public sealed class AssistantQueryInterpreterException : Exception
{
    public AssistantQueryInterpreterException(string failureCode, bool unavailable = false, bool timeout = false, Exception? innerException = null)
        : base(failureCode, innerException)
    {
        FailureCode = failureCode;
        Unavailable = unavailable;
        Timeout = timeout;
    }

    public string FailureCode { get; }
    public bool Unavailable { get; }
    public bool Timeout { get; }
}

public sealed record AssistantQueryActor(
    Guid? UserId,
    bool IsIntegration,
    IReadOnlySet<string> IntegrationPermissions);

public sealed record AssistantQueryItem(
    string RecordType,
    Guid RecordId,
    string Title,
    string? Detail,
    DateOnly? DueDate,
    DateTime? StartsAtUtc,
    string? Status,
    string Href,
    Guid? CustomerId = null);

public sealed record AssistantQueryAnswer(
    string Status,
    string Intent,
    AssistantQueryScope? Scope,
    string AnswerText,
    DateTime AsOfUtc,
    IReadOnlyList<AssistantQueryItem> Items,
    int Total,
    bool HasMore,
    string? ClarificationCode,
    string? TranscribedQueryText = null,
    AssistantQueryConversationContext? ConversationContext = null,
    AssistantQueryAppliedPeriod? AppliedPeriod = null,
    Guid? ResolvedCustomerId = null);

public sealed record AssistantQueryAppliedPeriod(
    AssistantQueryRangeKind Kind,
    AssistantQueryTemporalDirection? Direction,
    AssistantQueryTemporalUnit? Unit,
    int? Amount,
    DateOnly? FromDate,
    DateOnly? ToDate);
