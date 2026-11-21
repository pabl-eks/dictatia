using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dictatia.Api.Commitments.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Dictatia.Api.Commitments.Application;

/// <summary>A bounded, read-only due-date projection for the shared calendar.</summary>
public sealed record CommitmentCalendarQuery(
    DateOnly FromDate,
    DateOnly ToDate,
    Guid? CustomerId,
    CommitmentStatus? Status,
    Guid? AssignedUserId,
    string? Cursor,
    int Limit);

public sealed record CommitmentCalendarItem(
    Guid Id,
    Guid? CustomerId,
    string Description,
    CommitmentCategory Category,
    CommitmentStatus Status,
    DateOnly DueDate,
    Guid AssignedUserId);

public sealed record CommitmentCalendarPage(
    IReadOnlyList<CommitmentCalendarItem> Items,
    string? NextCursor,
    bool HasMore,
    Dictionary<string, string[]> Errors)
{
    public static CommitmentCalendarPage Validation(Dictionary<string, string[]> errors) => new([], null, false, errors);
}

public sealed class CommitmentCalendarQueryService(
    DictatiaDbContext db,
    IDataProtectionProvider dataProtectionProvider)
{
    private const int CursorVersion = 1;
    private readonly IDataProtector cursorProtector = dataProtectionProvider.CreateProtector("Dictatia.Commitments.CalendarCursor.v1");

    public async Task<CommitmentCalendarPage> ListAsync(CommitmentCalendarQuery request, CancellationToken cancellationToken)
    {
        var cursorResult = DecodeCursor(request);
        if (cursorResult.Errors.Count > 0) return CommitmentCalendarPage.Validation(cursorResult.Errors);

        var query = db.Commitments.AsNoTracking()
            .Where(item => item.DueDate.HasValue && item.DueDate.Value >= request.FromDate && item.DueDate.Value < request.ToDate);
        if (request.CustomerId is { } customerId) query = query.Where(item => item.CustomerId == customerId);
        if (request.Status is { } status) query = query.Where(item => item.Status == status);
        if (request.AssignedUserId is { } assignedUserId) query = query.Where(item => item.AssignedUserId == assignedUserId);

        if (cursorResult.Value is { } cursor)
        {
            query = query.Where(item => item.DueDate!.Value > cursor.LastDueDateValue ||
                (item.DueDate == cursor.LastDueDateValue && item.Id.CompareTo(cursor.LastIdValue) > 0));
        }

        var rows = await query.OrderBy(item => item.DueDate).ThenBy(item => item.Id)
            .Select(item => new CommitmentCalendarItem(
                item.Id,
                item.CustomerId,
                item.Description,
                item.Category,
                item.Status,
                item.DueDate!.Value,
                item.AssignedUserId))
            .Take(request.Limit + 1)
            .ToListAsync(cancellationToken);

        var hasMore = rows.Count > request.Limit;
        if (hasMore) rows.RemoveAt(rows.Count - 1);
        var nextCursor = hasMore && rows.Count > 0
            ? EncodeCursor(request, rows[^1].DueDate, rows[^1].Id)
            : null;
        return new CommitmentCalendarPage(rows, nextCursor, hasMore, []);
    }

    private (CalendarCursor? Value, Dictionary<string, string[]> Errors) DecodeCursor(CommitmentCalendarQuery request)
    {
        if (string.IsNullOrWhiteSpace(request.Cursor)) return (null, []);
        if (request.Cursor.Length > 2048) return CursorError("Cursor exceeds the maximum length.");

        try
        {
            var protectedText = Encoding.UTF8.GetString(Base64UrlDecode(request.Cursor));
            var cursor = JsonSerializer.Deserialize<CalendarCursor>(cursorProtector.Unprotect(protectedText));
            if (cursor is null || cursor.Version != CursorVersion ||
                !Guid.TryParse(cursor.LastId, out _) ||
                !DateOnly.TryParseExact(cursor.LastDueDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out _))
                return CursorError("Cursor is invalid.");

            if (!string.Equals(cursor.FromDate, FormatDate(request.FromDate), StringComparison.Ordinal) ||
                !string.Equals(cursor.ToDate, FormatDate(request.ToDate), StringComparison.Ordinal) ||
                !string.Equals(cursor.CustomerId, request.CustomerId?.ToString("D"), StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(cursor.Status, request.Status?.ToString(), StringComparison.Ordinal) ||
                !string.Equals(cursor.AssignedUserId, request.AssignedUserId?.ToString("D"), StringComparison.OrdinalIgnoreCase) ||
                cursor.Limit != request.Limit)
                return CursorError("Cursor does not match the requested filters.");

            return (cursor with
            {
                LastDueDateValue = DateOnly.ParseExact(cursor.LastDueDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                LastIdValue = Guid.Parse(cursor.LastId)
            }, []);
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException or JsonException)
        {
            return CursorError("Cursor is invalid.");
        }
    }

    private string EncodeCursor(CommitmentCalendarQuery request, DateOnly lastDueDate, Guid lastId)
    {
        var cursor = new CalendarCursor(
            CursorVersion,
            FormatDate(request.FromDate),
            FormatDate(request.ToDate),
            request.CustomerId?.ToString("D"),
            request.Status?.ToString(),
            request.AssignedUserId?.ToString("D"),
            request.Limit,
            FormatDate(lastDueDate),
            lastId.ToString("D"));
        var protectedText = cursorProtector.Protect(JsonSerializer.Serialize(cursor));
        return Base64UrlEncode(Encoding.UTF8.GetBytes(protectedText));
    }

    private static (CalendarCursor? Value, Dictionary<string, string[]> Errors) CursorError(string message) =>
        (null, new Dictionary<string, string[]>(StringComparer.Ordinal) { ["cursor"] = [message] });

    private static string FormatDate(DateOnly value) => value.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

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
        string FromDate,
        string ToDate,
        string? CustomerId,
        string? Status,
        string? AssignedUserId,
        int Limit,
        string LastDueDate,
        string LastId)
    {
        [System.Text.Json.Serialization.JsonIgnore]
        public DateOnly LastDueDateValue { get; init; }

        [System.Text.Json.Serialization.JsonIgnore]
        public Guid LastIdValue { get; init; }
    }
}
