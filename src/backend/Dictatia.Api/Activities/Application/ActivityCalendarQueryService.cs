using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dictatia.Api.Activities.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Dictatia.Api.Activities.Application;

/// <summary>
/// A bounded, read-only projection used by Calendar. This intentionally stays
/// separate from ActivityQueryService because the timeline has different scope,
/// ordering and cursor semantics.
/// </summary>
public sealed record ActivityCalendarQuery(
    DateTime FromUtc,
    DateTime ToUtc,
    Guid? CustomerId,
    ActivityType? Type,
    ActivityStatus? Status,
    Guid? ResponsibleUserId,
    string? Cursor,
    int Limit);

public sealed record ActivityCalendarItem(
    Guid Id,
    Guid CustomerId,
    string Title,
    ActivityType Type,
    ActivityStatus Status,
    DateTime StartsAtUtc,
    DateTime? EndsAtUtc,
    Guid? ResponsibleUserId);

public sealed record ActivityCalendarPage(
    IReadOnlyList<ActivityCalendarItem> Items,
    string? NextCursor,
    bool HasMore,
    Dictionary<string, string[]> Errors)
{
    public static ActivityCalendarPage Validation(Dictionary<string, string[]> errors) => new([], null, false, errors);
}

public sealed class ActivityCalendarQueryService(
    DictatiaDbContext db,
    IDataProtectionProvider dataProtectionProvider)
{
    private const int CursorVersion = 1;
    private readonly IDataProtector cursorProtector = dataProtectionProvider.CreateProtector("Dictatia.Activities.CalendarCursor.v1");

    public async Task<ActivityCalendarPage> ListAsync(ActivityCalendarQuery request, CancellationToken cancellationToken)
    {
        var cursorResult = DecodeCursor(request);
        if (cursorResult.Errors.Count > 0) return ActivityCalendarPage.Validation(cursorResult.Errors);

        var query = db.Activities.AsNoTracking().AsQueryable();
        query = query.Where(activity =>
            (activity.StartsAtUtc < request.ToUtc && activity.EndsAtUtc != null &&
             activity.EndsAtUtc > activity.StartsAtUtc && activity.EndsAtUtc > request.FromUtc) ||
            ((activity.EndsAtUtc == null || activity.EndsAtUtc == activity.StartsAtUtc) &&
             activity.StartsAtUtc >= request.FromUtc && activity.StartsAtUtc < request.ToUtc));

        if (request.CustomerId is { } customerId) query = query.Where(activity => activity.CustomerId == customerId);
        if (request.Type is { } type) query = query.Where(activity => activity.Type == type);
        if (request.Status is { } status) query = query.Where(activity => activity.Status == status);
        if (request.ResponsibleUserId is { } responsibleUserId)
            query = query.Where(activity => activity.ResponsibleUserId == responsibleUserId);

        if (cursorResult.Value is { } cursor)
        {
            query = query.Where(activity => activity.StartsAtUtc > cursor.LastStartsAtUtcValue ||
                (activity.StartsAtUtc == cursor.LastStartsAtUtcValue && activity.Id.CompareTo(cursor.LastIdValue) > 0));
        }

        var rows = await query.OrderBy(activity => activity.StartsAtUtc).ThenBy(activity => activity.Id)
            .Select(activity => new ActivityCalendarItem(
                activity.Id,
                activity.CustomerId,
                activity.Title,
                activity.Type,
                activity.Status,
                activity.StartsAtUtc,
                activity.EndsAtUtc,
                activity.ResponsibleUserId))
            .Take(request.Limit + 1)
            .ToListAsync(cancellationToken);

        var hasMore = rows.Count > request.Limit;
        if (hasMore) rows.RemoveAt(rows.Count - 1);
        var nextCursor = hasMore && rows.Count > 0
            ? EncodeCursor(request, rows[^1].StartsAtUtc, rows[^1].Id)
            : null;
        return new ActivityCalendarPage(rows, nextCursor, hasMore, []);
    }

    private (CalendarCursor? Value, Dictionary<string, string[]> Errors) DecodeCursor(ActivityCalendarQuery request)
    {
        if (string.IsNullOrWhiteSpace(request.Cursor)) return (null, []);
        if (request.Cursor.Length > 2048) return CursorError("Cursor exceeds the maximum length.");

        try
        {
            var protectedText = Encoding.UTF8.GetString(Base64UrlDecode(request.Cursor));
            var cursor = JsonSerializer.Deserialize<CalendarCursor>(cursorProtector.Unprotect(protectedText));
            if (cursor is null || cursor.Version != CursorVersion ||
                !Guid.TryParse(cursor.LastId, out _) ||
                !DateTime.TryParse(cursor.LastStartsAtUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out _))
                return CursorError("Cursor is invalid.");

            if (!string.Equals(cursor.FromUtc, FormatDate(request.FromUtc), StringComparison.Ordinal) ||
                !string.Equals(cursor.ToUtc, FormatDate(request.ToUtc), StringComparison.Ordinal) ||
                !string.Equals(cursor.CustomerId, request.CustomerId?.ToString("D"), StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(cursor.Type, request.Type?.ToString(), StringComparison.Ordinal) ||
                !string.Equals(cursor.Status, request.Status?.ToString(), StringComparison.Ordinal) ||
                !string.Equals(cursor.ResponsibleUserId, request.ResponsibleUserId?.ToString("D"), StringComparison.OrdinalIgnoreCase) ||
                cursor.Limit != request.Limit)
                return CursorError("Cursor does not match the requested filters.");

            return (cursor with
            {
                LastStartsAtUtcValue = DateTime.SpecifyKind(DateTime.Parse(cursor.LastStartsAtUtc, null,
                    System.Globalization.DateTimeStyles.RoundtripKind), DateTimeKind.Utc),
                LastIdValue = Guid.Parse(cursor.LastId)
            }, []);
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException or JsonException)
        {
            return CursorError("Cursor is invalid.");
        }
    }

    private string EncodeCursor(ActivityCalendarQuery request, DateTime lastStartsAtUtc, Guid lastId)
    {
        var cursor = new CalendarCursor(
            CursorVersion,
            FormatDate(request.FromUtc),
            FormatDate(request.ToUtc),
            request.CustomerId?.ToString("D"),
            request.Type?.ToString(),
            request.Status?.ToString(),
            request.ResponsibleUserId?.ToString("D"),
            request.Limit,
            FormatDate(lastStartsAtUtc),
            lastId.ToString("D"));
        var protectedText = cursorProtector.Protect(JsonSerializer.Serialize(cursor));
        return Base64UrlEncode(Encoding.UTF8.GetBytes(protectedText));
    }

    private static (CalendarCursor? Value, Dictionary<string, string[]> Errors) CursorError(string message) =>
        (null, new Dictionary<string, string[]>(StringComparer.Ordinal) { ["cursor"] = [message] });

    private static string FormatDate(DateTime value) =>
        value.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture);

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Base64UrlDecode(string value)
    {
        var base64 = value.Replace('-', '+').Replace('_', '/');
        base64 = base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '=');
        return Convert.FromBase64String(base64);
    }

    private sealed record CalendarCursor(
        int Version,
        string FromUtc,
        string ToUtc,
        string? CustomerId,
        string? Type,
        string? Status,
        string? ResponsibleUserId,
        int Limit,
        string LastStartsAtUtc,
        string LastId)
    {
        [System.Text.Json.Serialization.JsonIgnore]
        public DateTime LastStartsAtUtcValue { get; init; }

        [System.Text.Json.Serialization.JsonIgnore]
        public Guid LastIdValue { get; init; }
    }
}
