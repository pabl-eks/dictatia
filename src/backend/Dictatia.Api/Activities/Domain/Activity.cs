namespace Dictatia.Api.Activities.Domain;

using Dictatia.Api.Shared.Domain;

public enum ActivityType
{
    VISIT,
    CALL,
    EMAIL,
    MEETING,
    MESSAGE
}

public enum ActivityStatus
{
    PLANNED,
    COMPLETED,
    CANCELLED
}

public enum ActivityCreationOrigin
{
    STANDARD,
    HUMAN_CONFIRMED_AI_PROPOSAL
}

/// <summary>
/// A shared, manually recorded customer activity. The entity deliberately
/// contains no HTTP, persistence or authorization concerns.
/// </summary>
public sealed class Activity
{
    private Activity() { }

    public Activity(
        Guid customerId,
        string title,
        ActivityType type,
        ActivityStatus status,
        DateTime startsAtUtc,
        DateTime? endsAtUtc,
        string? notes,
        string? summary,
        string? location,
        Guid? responsibleUserId,
        DateTime nowUtc,
        Guid? userId,
        Guid? integrationId,
        Guid? id = null,
        ActivityCreationOrigin creationOrigin = ActivityCreationOrigin.STANDARD,
        Wgs84CoordinatePair? coordinates = null)
    {
        Id = id ?? Guid.NewGuid();
        CustomerId = RequireIdentifier(customerId, nameof(customerId));
        SetValues(title, type, status, startsAtUtc, endsAtUtc, notes, summary, location, responsibleUserId);
        SetCoordinates(coordinates);
        var createdAt = ToUtc(nowUtc, nameof(nowUtc));
        CreatedAtUtc = UpdatedAtUtc = createdAt;
        CreationOrigin = RequireCreationOrigin(creationOrigin);
        SetActor(userId, integrationId, nameof(userId));
        CreatedByUserId = UpdatedByUserId = userId;
        CreatedByIntegrationId = UpdatedByIntegrationId = integrationId;
        ConcurrencyToken = Guid.NewGuid();
    }

    // Kept for domain callers created before the Title field was introduced;
    // API-created activities always use the required title overload.
    public Activity(
        Guid customerId,
        ActivityType type,
        ActivityStatus status,
        DateTime startsAtUtc,
        DateTime? endsAtUtc,
        string? notes,
        string? summary,
        string? location,
        Guid? responsibleUserId,
        DateTime nowUtc,
        Guid? userId,
        Guid? integrationId,
        Guid? id = null)
        : this(customerId, LegacyTitle(type, startsAtUtc), type, status, startsAtUtc, endsAtUtc, notes, summary, location, responsibleUserId, nowUtc, userId, integrationId, id)
    {
    }

    public Guid Id { get; private set; }
    public Guid CustomerId { get; private set; }
    public string Title { get; private set; } = string.Empty;
    public ActivityType Type { get; private set; }
    public ActivityStatus Status { get; private set; }
    public DateTime StartsAtUtc { get; private set; }
    public DateTime? EndsAtUtc { get; private set; }
    public string? Notes { get; private set; }
    public string? Summary { get; private set; }
    public string? Location { get; private set; }
    public decimal? Latitude { get; private set; }
    public decimal? Longitude { get; private set; }
    public Guid? ResponsibleUserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }
    public Guid? CreatedByUserId { get; private set; }
    public Guid? CreatedByIntegrationId { get; private set; }
    public Guid? UpdatedByUserId { get; private set; }
    public Guid? UpdatedByIntegrationId { get; private set; }
    public ActivityCreationOrigin CreationOrigin { get; private set; } = ActivityCreationOrigin.STANDARD;
    public Guid ConcurrencyToken { get; private set; }
    public ICollection<ActivityContact> Contacts { get; private set; } = new List<ActivityContact>();

    public void ApplyUpdate(
        string title,
        ActivityType type,
        ActivityStatus status,
        DateTime startsAtUtc,
        DateTime? endsAtUtc,
        string? notes,
        string? summary,
        string? location,
        Guid? responsibleUserId,
        DateTime nowUtc,
        Guid? userId,
        Guid? integrationId)
    {
        SetValues(title, type, status, startsAtUtc, endsAtUtc, notes, summary, location, responsibleUserId);
        UpdatedAtUtc = ToUtc(nowUtc, nameof(nowUtc));
        SetActor(userId, integrationId, nameof(userId));
        UpdatedByUserId = userId;
        UpdatedByIntegrationId = integrationId;
        ConcurrencyToken = Guid.NewGuid();
    }

    public void ApplyUpdate(
        string title,
        ActivityType type,
        ActivityStatus status,
        DateTime startsAtUtc,
        DateTime? endsAtUtc,
        string? notes,
        string? summary,
        string? location,
        Guid? responsibleUserId,
        DateTime nowUtc,
        Guid? userId,
        Guid? integrationId,
        Wgs84CoordinatePair? coordinates)
    {
        ApplyUpdate(title, type, status, startsAtUtc, endsAtUtc, notes, summary, location,
            responsibleUserId, nowUtc, userId, integrationId);
        SetCoordinates(coordinates);
    }

    public void ApplyUpdate(
        ActivityType type,
        ActivityStatus status,
        DateTime startsAtUtc,
        DateTime? endsAtUtc,
        string? notes,
        string? summary,
        string? location,
        Guid? responsibleUserId,
        DateTime nowUtc,
        Guid? userId,
        Guid? integrationId)
    {
        ApplyUpdate(Title, type, status, startsAtUtc, endsAtUtc, notes, summary, location, responsibleUserId, nowUtc, userId, integrationId);
    }

    private void SetValues(
        string title,
        ActivityType type,
        ActivityStatus status,
        DateTime startsAtUtc,
        DateTime? endsAtUtc,
        string? notes,
        string? summary,
        string? location,
        Guid? responsibleUserId)
    {
        if (!Enum.IsDefined(type)) throw new ArgumentOutOfRangeException(nameof(type));
        if (!Enum.IsDefined(status)) throw new ArgumentOutOfRangeException(nameof(status));

        var normalizedTitle = title?.Trim() ?? string.Empty;
        if (normalizedTitle.Length is < 1 or > 200)
            throw new ArgumentException("The title is required and must not exceed 200 characters.", nameof(title));

        var starts = ToUtc(startsAtUtc, nameof(startsAtUtc));
        DateTime? ends = endsAtUtc is null ? null : ToUtc(endsAtUtc.Value, nameof(endsAtUtc));
        if (ends is not null && ends < starts)
            throw new ArgumentException("The end instant cannot precede the start instant.", nameof(endsAtUtc));

        ValidateText(notes, nameof(notes), 20_000);
        ValidateText(summary, nameof(summary), 2_000);
        ValidateText(location, nameof(location), 500);

        Title = normalizedTitle;
        Type = type;
        Status = status;
        StartsAtUtc = starts;
        EndsAtUtc = ends;
        Notes = notes;
        Summary = summary;
        Location = location;
        ResponsibleUserId = responsibleUserId;
    }

    private static Guid RequireIdentifier(Guid value, string parameterName) =>
        value == Guid.Empty ? throw new ArgumentException("The identifier is required.", parameterName) : value;

    private static ActivityCreationOrigin RequireCreationOrigin(ActivityCreationOrigin value) =>
        Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value));

    private static string LegacyTitle(ActivityType type, DateTime startsAtUtc) =>
        $"{type} — {startsAtUtc.ToUniversalTime():yyyy-MM-dd HH:mm} UTC";

    private static DateTime ToUtc(DateTime value, string parameterName) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };

    private static void ValidateText(string? value, string parameterName, int maximumLength)
    {
        if (value is not null && value.Length > maximumLength)
            throw new ArgumentException($"The value cannot exceed {maximumLength} characters.", parameterName);
    }

    private static void SetActor(Guid? userId, Guid? integrationId, string parameterName)
    {
        if ((userId is null) == (integrationId is null))
            throw new ArgumentException("Exactly one actor is required.", parameterName);
    }

    private void SetCoordinates(Wgs84CoordinatePair? coordinates)
    {
        Latitude = coordinates?.Latitude;
        Longitude = coordinates?.Longitude;
    }
}
