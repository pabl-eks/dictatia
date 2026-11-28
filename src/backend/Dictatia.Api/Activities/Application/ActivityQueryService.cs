using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dictatia.Api.Activities.Domain;
using Dictatia.Api.Customers.Application;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Dictatia.Api.Activities.Application;

public enum ActivityTimelineSection
{
    Upcoming,
    History
}

public enum ActivitySearchType
{
    Visit,
    Call
}

public sealed record ActivitySearchItem(Guid Id, Guid CustomerId, string Title, DateTime StartsAtUtc, string Status);

public sealed record ActivityTimelineQuery(
    Guid? CustomerId,
    Guid? CommercialGroupId,
    ActivityType? Type,
    ActivityStatus? Status,
    string? Query,
    DateTime? FromUtc,
    DateTime? ToUtc,
    ActivityTimelineSection Section,
    string? Cursor,
    string? TimelineReference,
    int Limit,
    bool RequireCustomer,
    Guid? ResponsibleUserId = null);

public sealed record ActivityTimelineResult(
    IReadOnlyList<Activity> Items,
    string? NextCursor,
    bool HasMore,
    DateTime AsOfUtc,
    ActivityTimelineSection Section,
    string? TimelineReference,
    Dictionary<string, string[]> Errors,
    bool CustomerNotFound)
{
    public static ActivityTimelineResult Validation(Dictionary<string, string[]> errors) =>
        new([], null, false, DateTime.UtcNow, ActivityTimelineSection.Upcoming, null, errors, false);

    public static ActivityTimelineResult NotFound(ActivityTimelineSection section) =>
        new([], null, false, DateTime.UtcNow, section, null, [], true);
}

/// <summary>
/// Runs the bounded timeline queries in PostgreSQL. Cursors and timeline
/// references are protected, query-bound values rather than client-supplied
/// offsets or access grants.
/// </summary>
public sealed class ActivityQueryService(
    DictatiaDbContext db,
    CustomerService customers,
    IDataProtectionProvider dataProtectionProvider,
    TimeProvider timeProvider)
{
    private const int CursorVersion = 2;
    private const int TimelineReferenceVersion = 1;
    private static readonly TimeSpan TimelineReferenceLifetime = TimeSpan.FromMinutes(30);
    private readonly IDataProtector cursorProtector = dataProtectionProvider.CreateProtector("Dictatia.Activities.TimelineCursor.v1");
    private readonly IDataProtector timelineReferenceProtector = dataProtectionProvider.CreateProtector("Dictatia.Activities.TimelineReference.v1");

    public async Task<ActivityTimelineResult> ListAsync(ActivityTimelineQuery request, CancellationToken cancellationToken)
    {
        if (request.RequireCustomer && request.CustomerId is { } customerId &&
            !await customers.CustomerExistsAsync(customerId, cancellationToken))
            return ActivityTimelineResult.NotFound(request.Section);

        var reference = DecodeTimelineReference(request);
        if (reference.Errors.Count > 0) return ActivityTimelineResult.Validation(reference.Errors);

        var cursor = DecodeCursor(request);
        if (cursor.Errors.Count > 0) return ActivityTimelineResult.Validation(cursor.Errors);

        var asOfUtc = cursor.Value?.AsOfUtcValue ?? reference.Value?.AsOfUtcValue ?? UtcNow();
        var timelineReference = request.TimelineReference ?? cursor.Value?.TimelineReference;
        if (string.IsNullOrWhiteSpace(timelineReference))
            timelineReference = EncodeTimelineReference(request, asOfUtc);
        var query = db.Activities.AsNoTracking().AsQueryable();
        if (request.ResponsibleUserId is { } responsibleUserId)
            query = query.Where(activity => activity.ResponsibleUserId == responsibleUserId);
        if (request.CustomerId is { } scopedCustomerId)
            query = query.Where(activity => activity.CustomerId == scopedCustomerId);
        if (request.CommercialGroupId is { } groupId)
        {
            var memberIds = customers.CustomerIdsInCommercialGroup(groupId);
            query = query.Where(activity => memberIds.Contains(activity.CustomerId));
        }
        if (request.Type is { } type) query = query.Where(activity => activity.Type == type);
        if (request.Status is { } status) query = query.Where(activity => activity.Status == status);
        if (!string.IsNullOrWhiteSpace(request.Query))
        {
            var pattern = $"%{EscapeLike(request.Query)}%";
            query = query.Where(activity =>
                EF.Functions.ILike(activity.Title, pattern) ||
                EF.Functions.ILike(activity.Notes ?? string.Empty, pattern) ||
                EF.Functions.ILike(activity.Summary ?? string.Empty, pattern) ||
                EF.Functions.ILike(activity.Location ?? string.Empty, pattern));
        }
        if (request.FromUtc is { } fromUtc) query = query.Where(activity => activity.StartsAtUtc >= fromUtc);
        if (request.ToUtc is { } toUtc) query = query.Where(activity => activity.StartsAtUtc <= toUtc);

        query = request.Section == ActivityTimelineSection.Upcoming
            ? query.Where(activity => activity.Status == ActivityStatus.PLANNED && activity.StartsAtUtc >= asOfUtc)
            : query.Where(activity => activity.Status != ActivityStatus.PLANNED || activity.StartsAtUtc < asOfUtc);

        if (cursor.Value is { } position)
        {
            query = request.Section == ActivityTimelineSection.Upcoming
                ? query.Where(activity => activity.StartsAtUtc > position.LastStartsAtUtcValue ||
                    (activity.StartsAtUtc == position.LastStartsAtUtcValue && activity.Id.CompareTo(position.LastIdValue) > 0))
                : query.Where(activity => activity.StartsAtUtc < position.LastStartsAtUtcValue ||
                    (activity.StartsAtUtc == position.LastStartsAtUtcValue && activity.Id.CompareTo(position.LastIdValue) < 0));
        }

        var ordered = request.Section == ActivityTimelineSection.Upcoming
            ? query.OrderBy(activity => activity.StartsAtUtc).ThenBy(activity => activity.Id)
            : query.OrderByDescending(activity => activity.StartsAtUtc).ThenByDescending(activity => activity.Id);
        var rows = await ordered.Include(activity => activity.Contacts).Take(request.Limit + 1).ToListAsync(cancellationToken);
        var hasMore = rows.Count > request.Limit;
        if (hasMore) rows.RemoveAt(rows.Count - 1);

        var nextCursor = hasMore && rows.Count > 0
            ? EncodeCursor(request, asOfUtc, rows[^1].StartsAtUtc, rows[^1].Id, timelineReference)
            : null;
        return new ActivityTimelineResult(rows, nextCursor, hasMore, asOfUtc, request.Section, timelineReference, [], false);
    }

    // Assistant queries are single pages with a total over exactly the same filters.
    public async Task<(IReadOnlyList<ActivitySearchItem> Items, int Total)> SearchAsync(
        Guid? customerId, Guid? responsibleUserId, ActivitySearchType? type, bool upcoming,
        DateTime? fromUtc, DateTime? toUtc, IReadOnlyList<string> titleTerms,
        bool descending, int limit, CancellationToken cancellationToken)
    {
        var status = upcoming ? ActivityStatus.PLANNED : ActivityStatus.COMPLETED;
        var query = db.Activities.AsNoTracking().Where(activity => activity.Status == status);
        if (customerId is { } customer) query = query.Where(activity => activity.CustomerId == customer);
        if (responsibleUserId is { } owner) query = query.Where(activity => activity.ResponsibleUserId == owner);
        if (type is { } filter)
        {
            var activityType = ToDomainType(filter);
            query = query.Where(activity => activity.Type == activityType);
        }
        if (fromUtc is { } from) query = query.Where(activity => activity.StartsAtUtc >= from);
        if (toUtc is { } to) query = query.Where(activity => activity.StartsAtUtc <= to);
        foreach (var term in titleTerms)
        {
            var pattern = $"%{EscapeLike(term)}%";
            query = query.Where(activity => EF.Functions.ILike(activity.Title, pattern, "\\"));
        }

        var total = await query.CountAsync(cancellationToken);
        var ordered = descending
            ? query.OrderByDescending(activity => activity.StartsAtUtc).ThenByDescending(activity => activity.Id)
            : query.OrderBy(activity => activity.StartsAtUtc).ThenBy(activity => activity.Id);
        var statusName = status.ToString();
        var items = await ordered.Take(limit)
            .Select(activity => new ActivitySearchItem(activity.Id, activity.CustomerId, activity.Title,
                activity.StartsAtUtc, statusName))
            .ToListAsync(cancellationToken);
        return (items, total);
    }

    public Task<int> CountCompletedVisitsSinceAsync(
        DateTime fromUtc,
        DateTime? toUtc,
        Guid? responsibleUserId,
        Guid? customerId,
        CancellationToken cancellationToken) =>
        CountCompletedActivitiesSinceAsync(ActivityType.VISIT, fromUtc, toUtc, responsibleUserId, customerId, cancellationToken);

    public Task<int> CountCompletedActivitiesSinceAsync(
        ActivityType type,
        DateTime fromUtc,
        DateTime? toUtc,
        Guid? responsibleUserId,
        Guid? customerId,
        CancellationToken cancellationToken)
    {
        var query = db.Activities.AsNoTracking()
            .Where(activity => activity.Type == type && activity.Status == ActivityStatus.COMPLETED && activity.StartsAtUtc >= fromUtc);
        if (toUtc is { } upperBound) query = query.Where(activity => activity.StartsAtUtc <= upperBound);
        if (responsibleUserId is { } ownerId) query = query.Where(activity => activity.ResponsibleUserId == ownerId);
        if (customerId is { } targetCustomerId) query = query.Where(activity => activity.CustomerId == targetCustomerId);
        return query.CountAsync(cancellationToken);
    }

    public Task<int> CountPlannedActivitiesInRangeAsync(
        DateTime fromUtc,
        DateTime toUtc,
        Guid? responsibleUserId,
        ActivityType? type,
        CancellationToken cancellationToken,
        Guid? customerId = null)
    {
        if (fromUtc > toUtc) return Task.FromResult(0);
        var query = db.Activities.AsNoTracking()
            .Where(activity => activity.Status == ActivityStatus.PLANNED &&
                activity.StartsAtUtc >= fromUtc && activity.StartsAtUtc <= toUtc);
        if (type is { } activityType) query = query.Where(activity => activity.Type == activityType);
        if (responsibleUserId is { } ownerId) query = query.Where(activity => activity.ResponsibleUserId == ownerId);
        if (customerId is { } targetCustomerId) query = query.Where(activity => activity.CustomerId == targetCustomerId);
        return query.CountAsync(cancellationToken);
    }

    public async Task<HashSet<Guid>> FindCustomerIdsWithActivitySinceAsync(
        IReadOnlyCollection<Guid> customerIds,
        DateTime fromUtc,
        DateTime toUtc,
        Guid? responsibleUserId,
        CancellationToken cancellationToken,
        ActivitySearchType? type = null)
    {
        var ids = customerIds.Distinct().ToArray();
        if (ids.Length == 0) return [];
        var query = db.Activities.AsNoTracking()
            .Where(activity => ids.Contains(activity.CustomerId) && activity.StartsAtUtc >= fromUtc && activity.StartsAtUtc <= toUtc && activity.Status == ActivityStatus.COMPLETED);
        if (responsibleUserId is { } ownerId) query = query.Where(activity => activity.ResponsibleUserId == ownerId);
        if (type is { } filter)
        {
            var activityType = ToDomainType(filter);
            query = query.Where(activity => activity.Type == activityType);
        }
        var activeIds = await query.Select(activity => activity.CustomerId).Distinct().ToListAsync(cancellationToken);
        return activeIds.ToHashSet();
    }

    private static ActivityType ToDomainType(ActivitySearchType type) => type switch
    {
        ActivitySearchType.Visit => ActivityType.VISIT,
        ActivitySearchType.Call => ActivityType.CALL,
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };
    private (TimelineReferencePayload? Value, Dictionary<string, string[]> Errors) DecodeTimelineReference(ActivityTimelineQuery request)
    {
        if (string.IsNullOrWhiteSpace(request.TimelineReference)) return (null, []);
        if (request.TimelineReference.Length > 2048) return ReferenceError("Timeline reference exceeds the maximum length.");

        try
        {
            var protectedText = Encoding.UTF8.GetString(Base64UrlDecode(request.TimelineReference));
            var json = timelineReferenceProtector.Unprotect(protectedText);
            var reference = JsonSerializer.Deserialize<TimelineReferencePayload>(json);
            if (reference is null || reference.Version != TimelineReferenceVersion ||
                !DateTime.TryParse(reference.AsOfUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out _) ||
                !DateTime.TryParse(reference.ExpiresAtUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out _))
                return ReferenceError("Timeline reference is invalid.");

            var now = UtcNow();
            var expiresAt = DateTime.SpecifyKind(DateTime.Parse(reference.ExpiresAtUtc, null, System.Globalization.DateTimeStyles.RoundtripKind), DateTimeKind.Utc);
            if (expiresAt <= now) return ReferenceError("Timeline reference has expired.");

            var expectedCustomer = request.CustomerId?.ToString("D");
            var expectedGroup = request.CommercialGroupId?.ToString("D");
            if (!string.Equals(reference.CustomerId, expectedCustomer, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(reference.CommercialGroupId, expectedGroup, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(reference.Type, request.Type?.ToString(), StringComparison.Ordinal) ||
                !string.Equals(reference.Status, request.Status?.ToString(), StringComparison.Ordinal) ||
                !string.Equals(reference.Query, request.Query, StringComparison.Ordinal) ||
                !string.Equals(reference.FromUtc, FormatDate(request.FromUtc), StringComparison.Ordinal) ||
                !string.Equals(reference.ToUtc, FormatDate(request.ToUtc), StringComparison.Ordinal))
                return ReferenceError("Timeline reference does not match the requested filters.");

            var asOf = DateTime.SpecifyKind(DateTime.Parse(reference.AsOfUtc, null, System.Globalization.DateTimeStyles.RoundtripKind), DateTimeKind.Utc);
            return (reference with { AsOfUtcValue = asOf }, []);
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException or JsonException or InvalidOperationException)
        {
            return ReferenceError("Timeline reference is invalid.");
        }
    }

    private (TimelineCursor? Value, Dictionary<string, string[]> Errors) DecodeCursor(ActivityTimelineQuery request)
    {
        if (string.IsNullOrWhiteSpace(request.Cursor)) return (null, []);
        if (request.Cursor.Length > 2048) return CursorError("Cursor exceeds the maximum length.");

        try
        {
            var protectedText = Encoding.UTF8.GetString(Base64UrlDecode(request.Cursor));
            var json = cursorProtector.Unprotect(protectedText);
            var cursor = JsonSerializer.Deserialize<TimelineCursor>(json);
            if (cursor is null || (cursor.Version != 1 && cursor.Version != CursorVersion) ||
                !Guid.TryParse(cursor.LastId, out _) ||
                !DateTime.TryParse(cursor.AsOfUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out _) ||
                !DateTime.TryParse(cursor.LastStartsAtUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out _))
                return CursorError("Cursor is invalid.");

            var expectedCustomer = request.CustomerId?.ToString("D");
            var expectedGroup = request.CommercialGroupId?.ToString("D");
            if (!string.Equals(cursor.CustomerId, expectedCustomer, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(cursor.CommercialGroupId, expectedGroup, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(cursor.Type, request.Type?.ToString(), StringComparison.Ordinal) ||
                !string.Equals(cursor.Status, request.Status?.ToString(), StringComparison.Ordinal) ||
                !string.Equals(cursor.Query, request.Query, StringComparison.Ordinal) ||
                !string.Equals(cursor.FromUtc, FormatDate(request.FromUtc), StringComparison.Ordinal) ||
                !string.Equals(cursor.ToUtc, FormatDate(request.ToUtc), StringComparison.Ordinal) ||
                !string.Equals(cursor.Section, request.Section.ToString(), StringComparison.Ordinal))
                return CursorError("Cursor does not match the requested filters.");

            var asOf = DateTime.SpecifyKind(DateTime.Parse(cursor.AsOfUtc, null, System.Globalization.DateTimeStyles.RoundtripKind), DateTimeKind.Utc);
            var lastStarts = DateTime.SpecifyKind(DateTime.Parse(cursor.LastStartsAtUtc, null, System.Globalization.DateTimeStyles.RoundtripKind), DateTimeKind.Utc);
            return (cursor with { AsOfUtcValue = asOf, LastStartsAtUtcValue = lastStarts, LastIdValue = Guid.Parse(cursor.LastId) }, []);
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException or JsonException)
        {
            return CursorError("Cursor is invalid.");
        }
    }

    private string EncodeCursor(ActivityTimelineQuery request, DateTime asOfUtc, DateTime lastStartsAtUtc, Guid lastId, string timelineReference)
    {
        var cursor = new TimelineCursor(
            CursorVersion,
            request.CustomerId?.ToString("D"),
            request.CommercialGroupId?.ToString("D"),
            request.Type?.ToString(),
            request.Status?.ToString(),
            request.Query,
            FormatDate(request.FromUtc),
            FormatDate(request.ToUtc),
            request.Section.ToString(),
            FormatDate(asOfUtc)!,
            FormatDate(lastStartsAtUtc)!,
            lastId.ToString("D"),
            timelineReference);
        var protectedText = cursorProtector.Protect(JsonSerializer.Serialize(cursor));
        return Base64UrlEncode(Encoding.UTF8.GetBytes(protectedText));
    }

    private string EncodeTimelineReference(ActivityTimelineQuery request, DateTime asOfUtc)
    {
        var reference = new TimelineReferencePayload(
            TimelineReferenceVersion,
            request.CustomerId?.ToString("D"),
            request.CommercialGroupId?.ToString("D"),
            request.Type?.ToString(),
            request.Status?.ToString(),
            request.Query,
            FormatDate(request.FromUtc),
            FormatDate(request.ToUtc),
            FormatDate(asOfUtc)!,
            FormatDate(UtcNow().Add(TimelineReferenceLifetime))!);
        var protectedText = timelineReferenceProtector.Protect(JsonSerializer.Serialize(reference));
        return Base64UrlEncode(Encoding.UTF8.GetBytes(protectedText));
    }

    private static (TimelineCursor? Value, Dictionary<string, string[]> Errors) CursorError(string message) =>
        (null, new Dictionary<string, string[]>(StringComparer.Ordinal) { ["cursor"] = [message] });

    private static (TimelineReferencePayload? Value, Dictionary<string, string[]> Errors) ReferenceError(string message) =>
        (null, new Dictionary<string, string[]>(StringComparer.Ordinal) { ["timelineReference"] = [message] });

    private DateTime UtcNow() => timeProvider.GetUtcNow().UtcDateTime;

    private static string? FormatDate(DateTime? value) => value is null ? null : FormatDate(value.Value);
    private static string FormatDate(DateTime value) => value.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture);

    private static string Base64UrlEncode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Base64UrlDecode(string value)
    {
        var base64 = value.Replace('-', '+').Replace('_', '/');
        base64 = base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '=');
        return Convert.FromBase64String(base64);
    }

    private sealed record TimelineCursor(
        int Version,
        string? CustomerId,
        string? CommercialGroupId,
        string? Type,
        string? Status,
        string? Query,
        string? FromUtc,
        string? ToUtc,
        string Section,
        string AsOfUtc,
        string LastStartsAtUtc,
        string LastId,
        string? TimelineReference = null)
    {
        [System.Text.Json.Serialization.JsonIgnore]
        public DateTime AsOfUtcValue { get; init; }

        [System.Text.Json.Serialization.JsonIgnore]
        public DateTime LastStartsAtUtcValue { get; init; }

        [System.Text.Json.Serialization.JsonIgnore]
        public Guid LastIdValue { get; init; }
    }

    private sealed record TimelineReferencePayload(
        int Version,
        string? CustomerId,
        string? CommercialGroupId,
        string? Type,
        string? Status,
        string? Query,
        string? FromUtc,
        string? ToUtc,
        string AsOfUtc,
        string ExpiresAtUtc)
    {
        [System.Text.Json.Serialization.JsonIgnore]
        public DateTime AsOfUtcValue { get; init; }
    }

    private static string EscapeLike(string value) => value
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("%", "\\%", StringComparison.Ordinal)
        .Replace("_", "\\_", StringComparison.Ordinal);
}
