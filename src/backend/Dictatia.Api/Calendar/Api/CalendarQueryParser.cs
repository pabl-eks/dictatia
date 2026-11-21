using System.Globalization;
using System.Text.RegularExpressions;
using Dictatia.Api.Activities.Application;
using Dictatia.Api.Activities.Domain;
using Microsoft.AspNetCore.Http;

namespace Dictatia.Api.Calendar.Api;

public static partial class CalendarQueryParser
{
    private const int DefaultLimit = 100;
    private const int MaximumLimit = 100;
    private static readonly TimeSpan MaximumInterval = TimeSpan.FromDays(62);

    [GeneratedRegex("^\\d{4}-\\d{2}-\\d{2}T\\d{2}:\\d{2}:\\d{2}(?:\\.\\d{1,7})?(?:[zZ]|[+-]\\d{2}:\\d{2})$", RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitOffsetDateTimePattern();

    public static bool TryParse(
        IQueryCollection query,
        out ActivityCalendarQuery? request,
        out Dictionary<string, string[]> errors)
    {
        request = null;
        errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var fromText = ReadSingle(query, "fromUtc", required: true, errors);
        var toText = ReadSingle(query, "toUtc", required: true, errors);
        var customerText = ReadSingle(query, "customerId", required: false, errors);
        var typeText = ReadSingle(query, "type", required: false, errors);
        var statusText = ReadSingle(query, "status", required: false, errors);
        var responsibleText = ReadSingle(query, "responsibleUserId", required: false, errors);
        var limitText = ReadSingle(query, "limit", required: false, errors);
        var cursor = ReadSingle(query, "cursor", required: false, errors);

        DateTime fromUtc = default;
        DateTime toUtc = default;
        var validFrom = TryParseDateTime(fromText, out fromUtc);
        var validTo = TryParseDateTime(toText, out toUtc);
        if (!validFrom && !errors.ContainsKey("fromUtc"))
            errors["fromUtc"] = ["fromUtc must be an ISO 8601 date-time with an explicit UTC offset."];
        if (!validTo && !errors.ContainsKey("toUtc"))
            errors["toUtc"] = ["toUtc must be an ISO 8601 date-time with an explicit UTC offset."];
        if (validFrom && validTo)
        {
            if (toUtc <= fromUtc)
                errors["toUtc"] = ["toUtc must be later than fromUtc."];
            else if (toUtc - fromUtc > MaximumInterval)
                errors["toUtc"] = ["The requested interval cannot exceed 62 elapsed days."];
        }

        Guid? customerId = ParseOptionalGuid(customerText, "customerId", errors);
        Guid? responsibleUserId = ParseOptionalGuid(responsibleText, "responsibleUserId", errors);
        ActivityType? type = ParseOptionalEnum<ActivityType>(typeText, "type", errors);
        ActivityStatus? status = ParseOptionalEnum<ActivityStatus>(statusText, "status", errors);

        var limit = DefaultLimit;
        if (limitText is not null && (!int.TryParse(limitText, NumberStyles.None, CultureInfo.InvariantCulture, out limit) || limit is < 1 or > MaximumLimit))
            errors["limit"] = [$"limit must be between 1 and {MaximumLimit}."];
        if (cursor?.Length > 2048) errors["cursor"] = ["cursor cannot exceed 2048 characters."];

        if (errors.Count > 0 || !validFrom || !validTo) return false;
        request = new ActivityCalendarQuery(fromUtc, toUtc, customerId, type, status, responsibleUserId, cursor, limit);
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

    private static bool TryParseDateTime(string? value, out DateTime utc)
    {
        utc = default;
        if (value is null || !ExplicitOffsetDateTimePattern().IsMatch(value) ||
            !DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            return false;
        utc = parsed.UtcDateTime;
        return true;
    }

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
