using Dictatia.Api.AssistantQueries.Application;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class AssistantQueryDateRangeResolverTests
{
    private static readonly DateTime NowUtc = DateTime.SpecifyKind(new DateTime(2026, 11, 25, 12, 0, 0), DateTimeKind.Utc);

    [Theory]
    [InlineData("qué compromisos tengo para esta semana", "2026-11-23", "2026-11-29")]
    [InlineData("what commitments do I have next week", "2026-11-30", "2026-12-06")]
    [InlineData("commitments due pasado mañana", "2026-11-27", "2026-11-27")]
    [InlineData("commitments due the day before yesterday", "2026-11-23", "2026-11-23")]
    [InlineData("compromisos del mes pasado", "2026-10-01", "2026-10-31")]
    [InlineData("activities this quarter", "2026-10-01", "2026-12-31")]
    [InlineData("commitments last 14 days", "2026-11-12", "2026-11-25")]
    [InlineData("commitments next 2 weeks", "2026-11-26", "2026-12-09")]
    [InlineData("commitments past month", "2026-10-25", "2026-11-25")]
    [InlineData("customers with no activity in 60 days", "2026-09-27", "2026-11-25")]
    [InlineData("commitments el 25 de noviembre de 2026", "2026-11-25", "2026-11-25")]
    [InlineData("commitments from 2026-11-10 to 2026-11-13", "2026-11-10", "2026-11-13")]
    [InlineData("commitments before 2026-11-13", null, "2026-11-12")]
    [InlineData("commitments after 2026-11-13", "2026-11-14", null)]
    [InlineData("commitments in November 2026", "2026-11-01", "2026-11-30")]
    public void Resolves_common_English_and_Spanish_periods_to_inclusive_local_dates(string query, string? expectedFrom, string? expectedTo)
    {
        var result = Resolve(query, "Europe/Madrid", NowUtc);

        Assert.Equal(AssistantQueryDateRangeState.Resolved, result.State);
        Assert.Equal(expectedFrom is null ? null : DateOnly.Parse(expectedFrom), result.Range!.FromInclusive);
        Assert.Equal(expectedTo is null ? null : DateOnly.Parse(expectedTo), result.Range!.ToInclusive);
    }

    [Theory]
    [InlineData("my commitments next Friday")]
    [InlineData("mis compromisos para el próximo viernes")]
    [InlineData("commitments due 05/06/2026")]
    [InlineData("commitments in March")]
    [InlineData("commitments between 2026-11-20 and 2026-11-10")]
    public void Does_not_guess_ambiguous_or_invalid_dates(string query)
    {
        var result = Resolve(query, "Europe/Madrid", NowUtc);

        Assert.Equal(AssistantQueryDateRangeState.Unresolved, result.State);
        Assert.Null(result.Range);
    }

    [Fact]
    public void Uses_Monday_as_the_week_start_after_local_midnight_crosses_the_UTC_day()
    {
        var now = DateTime.SpecifyKind(new DateTime(2026, 11, 22, 23, 30, 0), DateTimeKind.Utc);

        var result = Resolve("this week", "Europe/Madrid", now);

        Assert.Equal(new DateOnly(2026, 11, 23), result.Range!.FromInclusive);
        Assert.Equal(new DateOnly(2026, 11, 29), result.Range.ToInclusive);
    }

    [Fact]
    public void Does_not_invent_a_date_range_when_the_question_has_no_temporal_phrase()
    {
        var result = Resolve("Show recent visits", "UTC", NowUtc);

        Assert.Equal(AssistantQueryDateRangeState.None, result.State);
        Assert.Null(result.Range);
    }

    private static AssistantQueryDateRangeResolution Resolve(string query, string timeZoneId, DateTime nowUtc) =>
        AssistantQueryDateRangeResolver.Resolve(query, TimeZoneInfo.FindSystemTimeZoneById(timeZoneId), nowUtc);
}
