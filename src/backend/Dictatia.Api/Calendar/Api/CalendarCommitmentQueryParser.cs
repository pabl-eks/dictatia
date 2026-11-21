using System.Globalization;
using Dictatia.Api.Commitments.Application;
using Dictatia.Api.Commitments.Domain;
using Microsoft.AspNetCore.Http;

namespace Dictatia.Api.Calendar.Api;

public static class CalendarCommitmentQueryParser
{
    private const int DefaultLimit = 100;
    private const int MaximumLimit = 100;
    private const int MaximumIntervalDays = 62;

    public static bool TryParse(
        IQueryCollection query,
        out CommitmentCalendarQuery? request,
        out Dictionary<string, string[]> errors)
    {
        request = null;
        errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var fromText = ReadSingle(query, "fromDate", required: true, errors);
        var toText = ReadSingle(query, "toDate", required: true, errors);
        var customerText = ReadSingle(query, "customerId", required: false, errors);
        var statusText = ReadSingle(query, "status", required: false, errors);
        var assignedUserText = ReadSingle(query, "assignedUserId", required: false, errors);
        var limitText = ReadSingle(query, "limit", required: false, errors);
        var cursor = ReadSingle(query, "cursor", required: false, errors);

        var validFrom = TryParseDate(fromText, out var fromDate);
        var validTo = TryParseDate(toText, out var toDate);
        if (!validFrom && !errors.ContainsKey("fromDate")) errors["fromDate"] = ["fromDate must be an ISO 8601 calendar date (yyyy-MM-dd)."];
        if (!validTo && !errors.ContainsKey("toDate")) errors["toDate"] = ["toDate must be an ISO 8601 calendar date (yyyy-MM-dd)."];
        if (validFrom && validTo)
        {
            var intervalDays = toDate.DayNumber - fromDate.DayNumber;
            if (intervalDays <= 0) errors["toDate"] = ["toDate must be later than fromDate."];
            else if (intervalDays > MaximumIntervalDays) errors["toDate"] = [$"The requested interval cannot exceed {MaximumIntervalDays} calendar days."];
        }

        var customerId = ParseOptionalGuid(customerText, "customerId", errors);
        var assignedUserId = ParseOptionalGuid(assignedUserText, "assignedUserId", errors);
        var status = ParseOptionalEnum<CommitmentStatus>(statusText, "status", errors);
        var limit = DefaultLimit;
        if (limitText is not null && (!int.TryParse(limitText, NumberStyles.None, CultureInfo.InvariantCulture, out limit) || limit is < 1 or > MaximumLimit))
            errors["limit"] = [$"limit must be between 1 and {MaximumLimit}."];
        if (cursor?.Length > 2048) errors["cursor"] = ["cursor cannot exceed 2048 characters."];

        if (errors.Count > 0 || !validFrom || !validTo) return false;
        request = new CommitmentCalendarQuery(fromDate, toDate, customerId, status, assignedUserId, cursor, limit);
        return true;
    }

    private static string? ReadSingle(IQueryCollection query, string name, bool required, Dictionary<string, string[]> errors)
    {
        if (!query.TryGetValue(name, out var values))
        {
            if (required) errors[name] = [$"{name} is required."];
            return null;
        }
        if (values.Count != 1)
        {
            errors[name] = [$"{name} must be supplied once."];
            return null;
        }
        var value = values[0];
        if (required && string.IsNullOrWhiteSpace(value)) errors[name] = [$"{name} is required."];
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static bool TryParseDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private static Guid? ParseOptionalGuid(string? value, string name, Dictionary<string, string[]> errors)
    {
        if (value is null) return null;
        if (Guid.TryParse(value, out var result) && result != Guid.Empty) return result;
        errors[name] = [$"{name} must be a non-empty UUID."];
        return null;
    }

    private static TEnum? ParseOptionalEnum<TEnum>(string? value, string name, Dictionary<string, string[]> errors)
        where TEnum : struct, Enum
    {
        if (value is null) return null;
        if (Enum.TryParse<TEnum>(value, ignoreCase: false, out var result) && Enum.IsDefined(result)) return result;
        errors[name] = [$"{name} is not a supported value."];
        return null;
    }
}
