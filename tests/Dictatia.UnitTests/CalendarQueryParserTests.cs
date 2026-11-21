using Dictatia.Api.Calendar.Api;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class CalendarQueryParserTests
{
    [Fact]
    public void Parses_explicit_offsets_and_normalizes_calendar_interval_to_utc()
    {
        var query = Query(
            ("fromUtc", "2026-10-25T00:00:00+02:00"),
            ("toUtc", "2026-10-25T23:00:00+01:00"),
            ("customerId", "d04a8be5-3d60-46eb-8d04-fc197db7a57a"),
            ("type", "VISIT"),
            ("status", "PLANNED"),
            ("responsibleUserId", "ad63e571-a8c3-43e2-b9c9-c2a2310bf326"));

        var valid = CalendarQueryParser.TryParse(query, out var request, out var errors);

        Assert.True(valid);
        Assert.Empty(errors);
        Assert.NotNull(request);
        Assert.Equal(new DateTime(2026, 10, 24, 22, 0, 0, DateTimeKind.Utc), request.FromUtc);
        Assert.Equal(new DateTime(2026, 10, 25, 22, 0, 0, DateTimeKind.Utc), request.ToUtc);
        Assert.Equal("VISIT", request.Type?.ToString());
        Assert.Equal("PLANNED", request.Status?.ToString());
        Assert.Equal(100, request.Limit);
    }

    [Fact]
    public void Accepts_exactly_sixty_two_elapsed_days()
    {
        var query = Query(
            ("fromUtc", "2026-01-01T00:00:00Z"),
            ("toUtc", "2026-03-04T00:00:00Z"));

        Assert.True(CalendarQueryParser.TryParse(query, out var request, out var errors));
        Assert.Empty(errors);
        Assert.Equal(TimeSpan.FromDays(62), request!.ToUtc - request.FromUtc);
    }

    [Theory]
    [InlineData("2026-10-25T00:00:00", "2026-10-26T00:00:00Z", "fromUtc")]
    [InlineData("2026-10-26T00:00:00Z", "2026-10-25T00:00:00Z", "toUtc")]
    [InlineData("2026-01-01T00:00:00Z", "2026-03-04T00:00:01Z", "toUtc")]
    public void Rejects_offsetless_reversed_or_excessive_intervals(string from, string to, string errorField)
    {
        var query = Query(("fromUtc", from), ("toUtc", to));

        Assert.False(CalendarQueryParser.TryParse(query, out var request, out var errors));
        Assert.Null(request);
        Assert.Contains(errorField, errors.Keys);
    }

    [Fact]
    public void Rejects_invalid_filters_limits_and_repeated_query_parameters()
    {
        var query = new QueryCollection(new Dictionary<string, StringValues>(StringComparer.Ordinal)
        {
            ["fromUtc"] = "2026-10-25T00:00:00Z",
            ["toUtc"] = "2026-10-26T00:00:00Z",
            ["customerId"] = "not-a-uuid",
            ["type"] = "TASK",
            ["status"] = "OPEN",
            ["responsibleUserId"] = "00000000-0000-0000-0000-000000000000",
            ["limit"] = "101",
            ["cursor"] = new StringValues(["first", "second"]),
        });

        Assert.False(CalendarQueryParser.TryParse(query, out _, out var errors));
        Assert.Contains("customerId", errors.Keys);
        Assert.Contains("type", errors.Keys);
        Assert.Contains("status", errors.Keys);
        Assert.Contains("responsibleUserId", errors.Keys);
        Assert.Contains("limit", errors.Keys);
        Assert.Contains("cursor", errors.Keys);
    }

    private static IQueryCollection Query(params (string Name, string Value)[] values) =>
        new QueryCollection(values.ToDictionary(item => item.Name, item => new StringValues(item.Value), StringComparer.Ordinal));
}
