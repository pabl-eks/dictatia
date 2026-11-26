namespace Dictatia.Api.AssistantQueries.Application;

public enum AssistantQueryIntent
{
    PENDING_COMMITMENTS,
    RECENT_VISITS,
    RECENT_CALLS,
    UPCOMING_ACTIVITIES,
    CUSTOMER_LAST_VISIT,
    CUSTOMER_LAST_CALL,
    CUSTOMER_ACTIVITY_GAPS,
    RECORD_INSTRUCTION,
    UNSUPPORTED,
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

public sealed record AssistantQueryCustomerReference(int Ordinal, Guid CustomerId);

/// <summary>Small, untrusted follow-up context. CRM identifiers are never sent to the intent provider.</summary>
public sealed record AssistantQueryConversationContext(
    AssistantQueryIntent Intent,
    AssistantQueryScope Scope,
    DateOnly? FromDate,
    DateOnly? ToDate,
    AssistantQueryActivityType? ActivityType,
    IReadOnlyList<AssistantQueryCustomerReference> CustomerReferences);

public sealed record AssistantQueryInterpretation(
    AssistantQueryIntent Intent,
    AssistantQueryScope Scope,
    int? LookbackDays = null,
    string? CustomerName = null,
    bool OverdueOnly = false,
    AssistantQueryActivityType? ActivityType = null,
    int? CustomerReferenceOrdinal = null,
    Guid? ResolvedCustomerId = null);

public interface IAssistantQueryIntentInterpreter
{
    Task<AssistantQueryInterpretation> InterpretAsync(string queryText, CancellationToken cancellationToken);

    Task<AssistantQueryInterpretation> InterpretAsync(string queryText, AssistantQueryConversationContext? conversationContext, CancellationToken cancellationToken) =>
        InterpretAsync(queryText, cancellationToken);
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
    AssistantQueryConversationContext? ConversationContext = null);
