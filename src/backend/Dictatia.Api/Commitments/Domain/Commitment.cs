namespace Dictatia.Api.Commitments.Domain;

public enum CommitmentCategory
{
    TASK,
    FOLLOW_UP,
    DELIVERABLE,
    OTHER
}

public enum CommitmentStatus
{
    OPEN,
    COMPLETED,
    CANCELLED
}

public enum CommitmentCreationOrigin
{
    STANDARD,
    HUMAN_CONFIRMED_AI_PROPOSAL
}

/// <summary>
/// A shared, manually maintained commitment. Relationships are immutable after
/// creation and terminal states cannot be edited or reopened.
/// </summary>
public sealed class Commitment
{
    private Commitment() { }

    public Commitment(
        string description,
        CommitmentCategory category,
        Guid assignedUserId,
        DateOnly? dueDate,
        Guid? activityId,
        Guid? customerId,
        DateTime nowUtc,
        Guid? userId,
        Guid? integrationId,
        Guid? id = null,
        CommitmentCreationOrigin creationOrigin = CommitmentCreationOrigin.STANDARD)
    {
        Id = id ?? Guid.NewGuid();
        Description = NormalizeDescription(description);
        Category = RequireCategory(category);
        AssignedUserId = RequireIdentifier(assignedUserId, nameof(assignedUserId));
        DueDate = dueDate;
        ActivityId = OptionalIdentifier(activityId, nameof(activityId));
        CustomerId = OptionalIdentifier(customerId, nameof(customerId));
        Status = CommitmentStatus.OPEN;
        CreatedAtUtc = UpdatedAtUtc = ToUtc(nowUtc);
        CreationOrigin = RequireCreationOrigin(creationOrigin);
        SetActor(userId, integrationId);
        CreatedByUserId = UpdatedByUserId = userId;
        CreatedByIntegrationId = UpdatedByIntegrationId = integrationId;
        ConcurrencyToken = Guid.NewGuid();
    }

    public Guid Id { get; private set; }
    public string Description { get; private set; } = string.Empty;
    public CommitmentCategory Category { get; private set; }
    public CommitmentStatus Status { get; private set; }
    public Guid AssignedUserId { get; private set; }
    public DateOnly? DueDate { get; private set; }
    public Guid? ActivityId { get; private set; }
    public Guid? CustomerId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }
    public Guid? CreatedByUserId { get; private set; }
    public Guid? CreatedByIntegrationId { get; private set; }
    public Guid? UpdatedByUserId { get; private set; }
    public Guid? UpdatedByIntegrationId { get; private set; }
    public CommitmentCreationOrigin CreationOrigin { get; private set; } = CommitmentCreationOrigin.STANDARD;
    public Guid ConcurrencyToken { get; private set; }

    public void ApplyUpdate(
        string description,
        CommitmentCategory category,
        Guid assignedUserId,
        DateOnly? dueDate,
        CommitmentStatus status,
        DateTime nowUtc,
        Guid? userId,
        Guid? integrationId)
    {
        if (Status != CommitmentStatus.OPEN)
            throw new InvalidOperationException("A terminal commitment cannot be modified.");
        if (status != CommitmentStatus.OPEN && status is not (CommitmentStatus.COMPLETED or CommitmentStatus.CANCELLED))
            throw new ArgumentOutOfRangeException(nameof(status));

        Description = NormalizeDescription(description);
        Category = RequireCategory(category);
        AssignedUserId = RequireIdentifier(assignedUserId, nameof(assignedUserId));
        DueDate = dueDate;
        Status = status;
        UpdatedAtUtc = ToUtc(nowUtc);
        SetActor(userId, integrationId);
        UpdatedByUserId = userId;
        UpdatedByIntegrationId = integrationId;
        ConcurrencyToken = Guid.NewGuid();
    }

    public static string NormalizeDescription(string value)
    {
        var normalized = value?.Trim() ?? string.Empty;
        if (normalized.Length is < 1 or > 2_000)
            throw new ArgumentException("Description is required and must not exceed 2000 characters.", nameof(value));
        return normalized;
    }

    private static CommitmentCategory RequireCategory(CommitmentCategory value) =>
        Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value));

    private static CommitmentCreationOrigin RequireCreationOrigin(CommitmentCreationOrigin value) =>
        Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value));

    private static Guid RequireIdentifier(Guid value, string name) =>
        value == Guid.Empty ? throw new ArgumentException("The identifier is required.", name) : value;

    private static Guid? OptionalIdentifier(Guid? value, string name) =>
        value == Guid.Empty ? throw new ArgumentException("The identifier must be a valid UUID.", name) : value;

    private static DateTime ToUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };

    private static void SetActor(Guid? userId, Guid? integrationId)
    {
        if ((userId is null) == (integrationId is null))
            throw new ArgumentException("Exactly one actor is required.");
    }
}
