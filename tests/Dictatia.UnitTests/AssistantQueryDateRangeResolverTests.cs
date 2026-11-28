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

    [Fact]
    public void Structured_rolling_window_supports_word_amounts_and_future_ranges()
    {
        var temporal = new AssistantQueryTemporalIntent(AssistantQueryTemporalKind.ROLLING_WINDOW,
            AssistantQueryTemporalDirection.FUTURE, AssistantQueryTemporalUnit.WEEK, 8);

        var result = AssistantQueryDateRangeResolver.Resolve(temporal, null, TimeZoneInfo.Utc, NowUtc);

        Assert.Equal(AssistantQueryDateRangeState.Resolved, result.State);
        Assert.Equal(new DateOnly(2026, 11, 26), result.Range!.FromInclusive);
        Assert.Equal(new DateOnly(2027, 1, 20), result.Range.ToInclusive);
        Assert.Equal(AssistantQueryRangeKind.ROLLING_WINDOW, result.AppliedPeriod!.Kind);
        Assert.Equal(8, result.AppliedPeriod.Amount);

        var past = AssistantQueryDateRangeResolver.Resolve(new AssistantQueryTemporalIntent(
            AssistantQueryTemporalKind.ROLLING_WINDOW, AssistantQueryTemporalDirection.PAST,
            AssistantQueryTemporalUnit.WEEK, 8), null, TimeZoneInfo.Utc, NowUtc);
        Assert.Equal(new DateOnly(2026, 10, 1), past.Range!.FromInclusive);
        Assert.Equal(new DateOnly(2026, 11, 25), past.Range.ToInclusive);
    }

    [Fact]
    public void Structured_calendar_and_absolute_periods_are_computed_by_the_backend()
    {
        var nextQuarter = AssistantQueryDateRangeResolver.Resolve(
            new AssistantQueryTemporalIntent(AssistantQueryTemporalKind.CALENDAR_PERIOD,
                AssistantQueryTemporalDirection.NEXT, AssistantQueryTemporalUnit.QUARTER, 1),
            null, TimeZoneInfo.Utc, NowUtc);
        var absolute = AssistantQueryDateRangeResolver.Resolve(
            new AssistantQueryTemporalIntent(AssistantQueryTemporalKind.ABSOLUTE_RANGE,
                FromDate: new DateOnly(2026, 11, 1), ToDate: new DateOnly(2026, 11, 15)),
            null, TimeZoneInfo.Utc, NowUtc);

        Assert.Equal(new DateOnly(2027, 1, 1), nextQuarter.Range!.FromInclusive);
        Assert.Equal(new DateOnly(2027, 3, 31), nextQuarter.Range.ToInclusive);
        Assert.Equal(new DateOnly(2026, 11, 1), absolute.Range!.FromInclusive);
        Assert.Equal(new DateOnly(2026, 11, 15), absolute.Range.ToInclusive);
    }

    [Fact]
    public void Structured_relative_point_and_period_shift_are_calculated_deterministically()
    {
        var relativePoint = AssistantQueryDateRangeResolver.Resolve(
            new AssistantQueryTemporalIntent(AssistantQueryTemporalKind.RELATIVE_POINT,
                AssistantQueryTemporalDirection.PAST, AssistantQueryTemporalUnit.MONTH, 3),
            null, TimeZoneInfo.Utc, NowUtc);
        var previous = new AssistantQueryConversationContext(AssistantQueryIntent.PENDING_COMMITMENTS,
            AssistantQueryScope.TEAM, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 15), null, [],
            RangeKind: AssistantQueryRangeKind.ABSOLUTE_RANGE);
        var shifted = AssistantQueryDateRangeResolver.Resolve(new AssistantQueryTemporalIntent(
            AssistantQueryTemporalKind.MODIFY_PREVIOUS, AssistantQueryTemporalDirection.FUTURE,
            AssistantQueryTemporalUnit.MONTH, 1, Operation: AssistantQueryTemporalOperation.SHIFT,
            Edge: AssistantQueryTemporalEdge.BOTH), previous, TimeZoneInfo.Utc, NowUtc);

        Assert.Equal(new DateOnly(2026, 8, 25), relativePoint.Range!.FromInclusive);
        Assert.Equal(relativePoint.Range.FromInclusive, relativePoint.Range.ToInclusive);
        Assert.Equal(new DateOnly(2026, 12, 1), shifted.Range!.FromInclusive);
        Assert.Equal(new DateOnly(2026, 12, 15), shifted.Range.ToInclusive);
    }

    [Fact]
    public void Structured_period_refinement_expands_and_shrinks_the_previous_range()
    {
        var previous = new AssistantQueryConversationContext(AssistantQueryIntent.PENDING_COMMITMENTS,
            AssistantQueryScope.PERSONAL, new DateOnly(2026, 10, 1), new DateOnly(2026, 11, 25), null, [],
            RangeKind: AssistantQueryRangeKind.ROLLING_WINDOW, RangeDirection: AssistantQueryTemporalDirection.PAST,
            RangeUnit: AssistantQueryTemporalUnit.WEEK, RangeAmount: 8);
        var expand = AssistantQueryDateRangeResolver.Resolve(new AssistantQueryTemporalIntent(
            AssistantQueryTemporalKind.MODIFY_PREVIOUS, AssistantQueryTemporalDirection.PAST,
            AssistantQueryTemporalUnit.WEEK, 12, Operation: AssistantQueryTemporalOperation.EXPAND,
            Edge: AssistantQueryTemporalEdge.START), previous, TimeZoneInfo.Utc, NowUtc);
        var shrink = AssistantQueryDateRangeResolver.Resolve(new AssistantQueryTemporalIntent(
            AssistantQueryTemporalKind.MODIFY_PREVIOUS, AssistantQueryTemporalDirection.PAST,
            AssistantQueryTemporalUnit.WEEK, 2, Operation: AssistantQueryTemporalOperation.SHRINK,
            Edge: AssistantQueryTemporalEdge.START), previous, TimeZoneInfo.Utc, NowUtc);

        Assert.Equal(new DateOnly(2026, 9, 3), expand.Range!.FromInclusive);
        Assert.Equal(new DateOnly(2026, 11, 25), expand.Range.ToInclusive);
        Assert.Equal(new DateOnly(2026, 11, 12), shrink.Range!.FromInclusive);
        Assert.Equal(new DateOnly(2026, 11, 25), shrink.Range.ToInclusive);
    }

    [Theory]
    [InlineData(AssistantQueryTemporalOperation.EXPAND, 8, "2027-01-17")]
    [InlineData(AssistantQueryTemporalOperation.EXPAND_BY, 8, "2027-01-24")]
    [InlineData(AssistantQueryTemporalOperation.SET_END, 8, "2027-01-20")]
    public void Modification_of_a_current_week_preserves_the_anchor_and_distinguishes_end_semantics(
        AssistantQueryTemporalOperation operation, int weeks, string end)
    {
        var previous = new AssistantQueryConversationContext(AssistantQueryIntent.PENDING_COMMITMENTS,
            AssistantQueryScope.PERSONAL, new DateOnly(2026, 11, 23), new DateOnly(2026, 11, 29), null, [],
            RangeKind: AssistantQueryRangeKind.CALENDAR_PERIOD, RangeDirection: AssistantQueryTemporalDirection.CURRENT);
        var result = AssistantQueryDateRangeResolver.Resolve(new AssistantQueryTemporalIntent(
            AssistantQueryTemporalKind.MODIFY_PREVIOUS, Unit: AssistantQueryTemporalUnit.WEEK,
            Amount: weeks, Operation: operation), previous, TimeZoneInfo.Utc, NowUtc);

        Assert.Equal(previous.FromDate, result.Range!.FromInclusive);
        Assert.Equal(DateOnly.ParseExact(end, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), result.Range.ToInclusive);
    }

    private static AssistantQueryDateRangeResolution Resolve(string query, string timeZoneId, DateTime nowUtc) =>
        AssistantQueryDateRangeResolver.Resolve(query, TimeZoneInfo.FindSystemTimeZoneById(timeZoneId), nowUtc);
}
