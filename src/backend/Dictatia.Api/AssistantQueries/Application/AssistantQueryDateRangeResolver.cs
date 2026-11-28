using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Dictatia.Api.AssistantQueries.Application;

public enum AssistantQueryDateRangeState
{
    None,
    Resolved,
    Unresolved
}

public sealed record AssistantQueryDateRange(DateOnly? FromInclusive, DateOnly? ToInclusive);

public sealed record AssistantQueryDateRangeResolution(
    AssistantQueryDateRangeState State,
    AssistantQueryDateRange? Range,
    AssistantQueryAppliedPeriod? AppliedPeriod = null)
{
    public static AssistantQueryDateRangeResolution None { get; } = new(AssistantQueryDateRangeState.None, null);
    public static AssistantQueryDateRangeResolution Cleared { get; } = new(AssistantQueryDateRangeState.Resolved, new(null, null));
    public static AssistantQueryDateRangeResolution Unresolved { get; } = new(AssistantQueryDateRangeState.Unresolved, null);
    public static AssistantQueryDateRangeResolution Resolved(DateOnly? fromInclusive, DateOnly? toInclusive) =>
        Resolved(fromInclusive, toInclusive, new AssistantQueryAppliedPeriod(
            AssistantQueryRangeKind.ABSOLUTE_RANGE, null, null, null, fromInclusive, toInclusive));
    public static AssistantQueryDateRangeResolution Resolved(DateOnly? fromInclusive, DateOnly? toInclusive,
        AssistantQueryAppliedPeriod appliedPeriod) =>
        new(AssistantQueryDateRangeState.Resolved, new(fromInclusive, toInclusive), appliedPeriod);
    public static AssistantQueryDateRangeResolution Resolved(AssistantQueryDateRange range,
        AssistantQueryAppliedPeriod appliedPeriod) =>
        new(AssistantQueryDateRangeState.Resolved, range, appliedPeriod);
}

/// <summary>
/// Resolves validated structured temporal intent against the caller's local
/// calendar. A bounded phrase parser remains a fallback for interpreters that
/// return no temporal intent; ambiguous wording is never guessed.
/// </summary>
public static class AssistantQueryDateRangeResolver
{
    private const int MaximumRollingDays = 3_660;
    private static readonly CultureInfo SpanishCulture = CultureInfo.GetCultureInfo("es-ES");
    private static readonly CultureInfo EnglishCulture = CultureInfo.GetCultureInfo("en-US");
    private static readonly string MonthPattern = "(?:january|jan|february|feb|march|mar|april|apr|may|june|jun|july|jul|august|aug|september|sept|sep|october|oct|november|nov|december|dec|enero|ene|febrero|marzo|abril|abr|mayo|junio|julio|agosto|ago|septiembre|setiembre|octubre|noviembre|diciembre|dic)";
    private static readonly Regex IsoDate = new(@"\b\d{4}-\d{1,2}-\d{1,2}\b", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex NumericDate = new(@"\b\d{1,2}[/.]\d{1,2}[/.]\d{4}\b", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex NamedDate = new($@"\b(?:\d{{1,2}}\s+(?:de\s+)?{MonthPattern}\s+(?:de\s+)?\d{{4}}|{MonthPattern}\s+\d{{1,2}},?\s+\d{{4}}|{MonthPattern}\s+(?:de\s+)?\d{{4}})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex RollingWindow = new(@"\b(?<direction>last|past|previous|next|upcoming|ultimos?|ultimas?|proximos?|proximas?|siguientes?)\s+(?<count>\d{1,4}|one|two|three|four|five|six|seven|eight|nine|ten|fifteen|twenty|thirty|sixty|ninety|hundred|un|una|uno|dos|tres|cuatro|cinco|seis|siete|ocho|nueve|diez|quince|veinte|treinta|sesenta|noventa|cien)\s+(?<unit>days?|weeks?|months?|years?|dias?|semanas?|mes(?:es)?|anos?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex RelativePoint = new(@"\b(?:in|within|dentro\s+de|en|hace)\s+(?<count>\d{1,4}|one|two|three|four|five|six|seven|eight|nine|ten|fifteen|twenty|thirty|sixty|ninety|un|una|uno|dos|tres|cuatro|cinco|seis|siete|ocho|nueve|diez|quince|veinte|treinta|sesenta|noventa)\s+(?<unit>days?|weeks?|months?|years?|dias?|semanas?|mes(?:es)?|anos?)\b|\b(?<count2>\d{1,4})\s+(?<unit2>days?|weeks?|months?|years?)\s+ago\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex TemporalCue = new(@"\b(today|hoy|yesterday|ayer|tomorrow|manana|week|weeks|semana|semanas|month|months|mes|meses|quarter|quarters|trimestre|trimestres|year|years|ano|anos|day|days|dia|dias|weekend|fin\s+de\s+semana)\b|\b(?:next|last|past|previous|upcoming|this|current|proximo|proxima|siguiente|pasado|pasada|anterior|este|esta)\s+(?:friday|monday|tuesday|wednesday|thursday|saturday|sunday|viernes|lunes|martes|miercoles|jueves|sabado|domingo)\b|\b(?:en|during|during\s+the|in|entre|desde|hasta|del|para)\s+(?:january|february|march|april|may|june|july|august|september|october|november|december|enero|febrero|marzo|abril|mayo|junio|julio|agosto|septiembre|setiembre|octubre|noviembre|diciembre)\b|\b\d{1,2}[/.]\d{1,2}[/.]\d{4}\b|\b\d{4}-\d{1,2}-\d{1,2}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex TemporalPeriodPhrase = new(@"\b(?:today|hoy|yesterday|ayer|tomorrow|manana|(?:this|current|next|last|previous|past|upcoming|esta|este|actual|siguiente|proximo|proxima|pasado|pasada|anterior|ultimo|ultima)\s+(?:week|semana|month|mes|quarter|trimestre|year|ano|weekend)|(?:week|semana|month|mes|quarter|trimestre|year|ano)\s+(?:que\s+viene|pasado|pasada|anterior|siguiente)|(?:last|past|previous|next|upcoming|ultimos?|ultimas?|proximos?|proximas?|siguientes?|hace|in|within|dentro\s+de|en)\s+(?:\d{1,4}|one|two|three|four|five|six|seven|eight|nine|ten|fifteen|twenty|thirty|sixty|ninety|un|uno|una|dos|tres|cuatro|cinco|seis|siete|ocho|nueve|diez|quince|veinte|treinta|sesenta|noventa)\s+(?:days?|weeks?|months?|years?|dias?|semanas?|mes(?:es)?|anos?)|day\s+(?:after\s+tomorrow|before\s+yesterday))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex BetweenRange = new(@"\bbetween\b.*\band\b|\bentre\b.*\by\b|\bfrom\b.*\bto\b|\bdesde\b.*\bhasta\b|\bdel\b.*\bal\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex BeforeDate = new(@"\b(before|prior\s+to|antes\s+de)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex AfterDate = new(@"\b(after|following|despues\s+de|posterior\s+a)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex SinceDate = new(@"\b(since|from|desde)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex UntilDate = new(@"\b(until|through|hasta|no\s+later\s+than|como\s+maximo|como\s+tarde)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex WeekOfDate = new(@"\b(week\s+of|semana\s+del)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex ThisWeekday = new(@"\b(?:this|este|esta)\s+(?<weekday>monday|tuesday|wednesday|thursday|friday|saturday|sunday|lunes|martes|miercoles|jueves|viernes|sabado|domingo)\b|\b(?<weekday2>monday|tuesday|wednesday|thursday|friday|saturday|sunday|lunes|martes|miercoles|jueves|viernes|sabado|domingo)\s+(?:of\s+this\s+week|this\s+week|de\s+esta\s+semana)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex AmbiguousWeekday = new(@"\b(?:next|proximo|proxima|siguiente)\s+(?:monday|tuesday|wednesday|thursday|friday|saturday|sunday|lunes|martes|miercoles|jueves|viernes|sabado|domingo)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly IReadOnlyDictionary<string, int> NumberWords = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
    {
        ["one"] = 1,
        ["two"] = 2,
        ["three"] = 3,
        ["four"] = 4,
        ["five"] = 5,
        ["six"] = 6,
        ["seven"] = 7,
        ["eight"] = 8,
        ["nine"] = 9,
        ["eleven"] = 11,
        ["twelve"] = 12,
        ["ten"] = 10,
        ["fifteen"] = 15,
        ["twenty"] = 20,
        ["thirty"] = 30,
        ["sixty"] = 60,
        ["ninety"] = 90,
        ["hundred"] = 100,
        ["un"] = 1,
        ["uno"] = 1,
        ["una"] = 1,
        ["dos"] = 2,
        ["tres"] = 3,
        ["cuatro"] = 4,
        ["cinco"] = 5,
        ["seis"] = 6,
        ["siete"] = 7,
        ["ocho"] = 8,
        ["nueve"] = 9,
        ["once"] = 11,
        ["doce"] = 12,
        ["diez"] = 10,
        ["quince"] = 15,
        ["veinte"] = 20,
        ["treinta"] = 30,
        ["sesenta"] = 60,
        ["noventa"] = 90,
        ["cien"] = 100
    };

    public static bool HasTemporalCue(string queryText)
    {
        var normalized = Normalize(queryText);
        return TemporalCue.IsMatch(normalized) || HasUnresolvedTemporalCue(normalized);
    }

    public static AssistantQueryDateRangeResolution Resolve(
        string queryText,
        TimeZoneInfo timeZone,
        DateTime nowUtc)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), timeZone));
        var normalized = Normalize(queryText);

        try
        {
            if (HasAmbiguousSubperiod(normalized) || TemporalPeriodPhrase.Matches(normalized).Count > 1)
                return AssistantQueryDateRangeResolution.Unresolved;

            if (TryResolveSimplePeriod(normalized, today, out var periodRange))
                return IsValidRange(periodRange, today) ? Resolved(periodRange) : AssistantQueryDateRangeResolution.Unresolved;

            if (TryResolveThisWeekday(normalized, today, out var weekdayRange, out var ambiguousWeekday))
                return Resolved(weekdayRange);
            if (ambiguousWeekday)
                return AssistantQueryDateRangeResolution.Unresolved;

            if (TryResolveRollingWindow(normalized, today, out var rollingRange, out var rollingWasAmbiguous))
                return rollingWasAmbiguous || !IsValidRange(rollingRange, today)
                    ? AssistantQueryDateRangeResolution.Unresolved
                    : Resolved(rollingRange);

            if (TryResolveRelativePoint(normalized, today, out var pointRange, out var pointWasAmbiguous))
                return pointWasAmbiguous || !IsValidRange(pointRange, today)
                    ? AssistantQueryDateRangeResolution.Unresolved
                    : Resolved(pointRange);

            if (TryResolveExplicitDate(normalized, out var absoluteRange, out var absoluteWasAmbiguous))
                return absoluteWasAmbiguous || !IsValidRange(absoluteRange, today)
                    ? AssistantQueryDateRangeResolution.Unresolved
                    : Resolved(absoluteRange);

            if (absoluteWasAmbiguous)
                return AssistantQueryDateRangeResolution.Unresolved;

            return HasUnresolvedTemporalCue(normalized)
                ? AssistantQueryDateRangeResolution.Unresolved
                : AssistantQueryDateRangeResolution.None;
        }
        catch (ArgumentOutOfRangeException)
        {
            return AssistantQueryDateRangeResolution.Unresolved;
        }
    }

    public static AssistantQueryDateRangeResolution Resolve(
        AssistantQueryTemporalIntent temporal,
        AssistantQueryConversationContext? previous,
        TimeZoneInfo timeZone,
        DateTime nowUtc)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(
            DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), timeZone));
        try
        {
            switch (temporal.Kind)
            {
                case AssistantQueryTemporalKind.NONE:
                    return AssistantQueryDateRangeResolution.None;
                case AssistantQueryTemporalKind.CLEAR:
                    return AssistantQueryDateRangeResolution.Cleared;
                case AssistantQueryTemporalKind.AMBIGUOUS:
                    return AssistantQueryDateRangeResolution.Unresolved;
                case AssistantQueryTemporalKind.CALENDAR_PERIOD:
                    if (temporal.Unit is not { } calendarUnit || temporal.Direction is not { } calendarDirection ||
                        temporal.Amount is not (null or 1))
                        return AssistantQueryDateRangeResolution.Unresolved;
                    var calendarRange = ResolveCalendarPeriod(calendarUnit, calendarDirection, today);
                    return calendarRange is { } calendar && IsValidRange(calendar, today)
                        ? Resolved(calendar, new AssistantQueryAppliedPeriod(AssistantQueryRangeKind.CALENDAR_PERIOD,
                            ContextDirection(calendarDirection), calendarUnit, 1, calendar.FromInclusive, calendar.ToInclusive))
                        : AssistantQueryDateRangeResolution.Unresolved;
                case AssistantQueryTemporalKind.ROLLING_WINDOW:
                    if (temporal.Unit is not { } rollingUnit || temporal.Direction is not (AssistantQueryTemporalDirection.PAST or AssistantQueryTemporalDirection.FUTURE) ||
                        temporal.Amount is not { } rollingAmount || !IsValidAmount(rollingUnit, rollingAmount))
                        return AssistantQueryDateRangeResolution.Unresolved;
                    var rollingRange = ResolveRollingWindow(rollingUnit, temporal.Direction.Value, rollingAmount, today);
                    return IsValidRange(rollingRange, today)
                        ? Resolved(rollingRange, new AssistantQueryAppliedPeriod(AssistantQueryRangeKind.ROLLING_WINDOW,
                            temporal.Direction, rollingUnit, rollingAmount, rollingRange.FromInclusive, rollingRange.ToInclusive))
                        : AssistantQueryDateRangeResolution.Unresolved;
                case AssistantQueryTemporalKind.ABSOLUTE_RANGE:
                    if (temporal.FromDate is null && temporal.ToDate is null)
                        return AssistantQueryDateRangeResolution.Unresolved;
                    var absoluteRange = new AssistantQueryDateRange(temporal.FromDate, temporal.ToDate);
                    return IsValidRange(absoluteRange, today)
                        ? Resolved(absoluteRange, new AssistantQueryAppliedPeriod(AssistantQueryRangeKind.ABSOLUTE_RANGE,
                            null, null, null, absoluteRange.FromInclusive, absoluteRange.ToInclusive))
                        : AssistantQueryDateRangeResolution.Unresolved;
                case AssistantQueryTemporalKind.RELATIVE_POINT:
                    if (temporal.Unit is not { } pointUnit || temporal.Direction is not (AssistantQueryTemporalDirection.PAST or AssistantQueryTemporalDirection.FUTURE) ||
                        temporal.Amount is not { } pointAmount || !IsValidAmount(pointUnit, pointAmount))
                        return AssistantQueryDateRangeResolution.Unresolved;
                    var pointDate = AddUnits(today, pointUnit, temporal.Direction == AssistantQueryTemporalDirection.PAST ? -pointAmount : pointAmount);
                    var pointRange = new AssistantQueryDateRange(pointDate, pointDate);
                    return IsValidRange(pointRange, today)
                        ? Resolved(pointRange, new AssistantQueryAppliedPeriod(AssistantQueryRangeKind.RELATIVE_POINT,
                            temporal.Direction, pointUnit, pointAmount, pointDate, pointDate))
                        : AssistantQueryDateRangeResolution.Unresolved;
                case AssistantQueryTemporalKind.MODIFY_PREVIOUS:
                    return ResolveModification(temporal, previous, today);
                default:
                    return AssistantQueryDateRangeResolution.Unresolved;
            }
        }
        catch (ArgumentOutOfRangeException)
        {
            return AssistantQueryDateRangeResolution.Unresolved;
        }
        catch (OverflowException)
        {
            return AssistantQueryDateRangeResolution.Unresolved;
        }
    }

    private static bool TryResolveSimplePeriod(string query, DateOnly today, out AssistantQueryDateRange range)
    {
        if (Matches(query, @"\b(today|hoy)\b")) return Set(today, today, out range);
        if (Matches(query, @"\b(day\s+before\s+yesterday|anteayer)\b")) return Set(today.AddDays(-2), today.AddDays(-2), out range);
        if (Matches(query, @"\b(day\s+after\s+tomorrow|pasado\s+manana)\b")) return Set(today.AddDays(2), today.AddDays(2), out range);
        if (Matches(query, @"\b(yesterday|ayer)\b")) return Set(today.AddDays(-1), today.AddDays(-1), out range);
        if (Matches(query, @"\b(tomorrow|manana)\b")) return Set(today.AddDays(1), today.AddDays(1), out range);

        var monday = StartOfWeek(today);
        if (Matches(query, @"\b(this|current|esta|este|actual)\s+(week|semana)\b|\besta\s+semana\b"))
            return Set(monday, monday.AddDays(6), out range);
        if (Matches(query, @"\b(next|upcoming|siguiente|proxima|proximo)\s+(week|semana)\b|\bsemana\s+(que\s+viene|siguiente|proxima)\b"))
            return Set(monday.AddDays(7), monday.AddDays(13), out range);
        if (Matches(query, @"\bpast\s+week\b")) return Set(today.AddDays(-7), today, out range);
        if (Matches(query, @"\b(last|previous|pasada|pasado|anterior|ultima|ultimo)\s+(week|semana)\b|\bsemana\s+(pasada|anterior|ultima)\b"))
            return Set(monday.AddDays(-7), monday.AddDays(-1), out range);

        if (Matches(query, @"\b(this|current|este|esta|actual)\s+(month|mes)\b|\beste\s+mes\b"))
            return Set(FirstOfMonth(today), LastOfMonth(today), out range);
        if (Matches(query, @"\b(next|upcoming|proximo|proxima|siguiente)\s+(month|mes)\b|\bel\s+mes\s+que\s+viene\b|\bmes\s+que\s+viene\b"))
        {
            var first = FirstOfMonth(today).AddMonths(1);
            return Set(first, LastOfMonth(first), out range);
        }
        if (Matches(query, @"\bpast\s+month\b")) return Set(today.AddMonths(-1), today, out range);
        if (Matches(query, @"\b(last|previous|pasado|pasada|anterior|ultimo|ultima)\s+(month|mes)\b|\bel\s+mes\s+pasado\b|\bmes\s+pasado\b"))
        {
            var first = FirstOfMonth(today).AddMonths(-1);
            return Set(first, LastOfMonth(first), out range);
        }

        if (Matches(query, @"\b(this|current|este|este|actual)\s+(quarter|trimestre)\b|\beste\s+trimestre\b"))
            return Set(FirstOfQuarter(today), FirstOfQuarter(today).AddMonths(3).AddDays(-1), out range);
        if (Matches(query, @"\b(next|upcoming|siguiente|proximo|proxima)\s+(quarter|trimestre)\b|\btrimestre\s+que\s+viene\b"))
        {
            var first = FirstOfQuarter(today).AddMonths(3);
            return Set(first, first.AddMonths(3).AddDays(-1), out range);
        }
        if (Matches(query, @"\bpast\s+quarter\b")) return Set(today.AddMonths(-3), today, out range);
        if (Matches(query, @"\b(last|previous|pasado|pasada|anterior|ultimo|ultima)\s+(quarter|trimestre)\b|\btrimestre\s+pasado\b"))
        {
            var first = FirstOfQuarter(today).AddMonths(-3);
            return Set(first, first.AddMonths(3).AddDays(-1), out range);
        }

        if (Matches(query, @"\b(this|current|este|esta|actual)\s+(year|ano)\b|\beste\s+ano\b"))
            return Set(new DateOnly(today.Year, 1, 1), new DateOnly(today.Year, 12, 31), out range);
        if (Matches(query, @"\b(next|upcoming|siguiente|proximo|proxima)\s+(year|ano)\b|\bano\s+que\s+viene\b"))
            return Set(new DateOnly(today.Year + 1, 1, 1), new DateOnly(today.Year + 1, 12, 31), out range);
        if (Matches(query, @"\bpast\s+year\b")) return Set(today.AddYears(-1), today, out range);
        if (Matches(query, @"\b(last|previous|pasado|pasada|anterior|ultimo|ultima)\s+(year|ano)\b|\bano\s+pasado\b"))
            return Set(new DateOnly(today.Year - 1, 1, 1), new DateOnly(today.Year - 1, 12, 31), out range);

        if (Matches(query, @"\b(this|este|esta)\s+weekend\b|\beste\s+fin\s+de\s+semana\b"))
        {
            var saturday = monday.AddDays(5);
            return Set(saturday, saturday.AddDays(1), out range);
        }
        if (Matches(query, @"\b(next|proximo|proxima|siguiente)\s+weekend\b|\bproximo\s+fin\s+de\s+semana\b"))
        {
            var saturday = monday.AddDays(12);
            return Set(saturday, saturday.AddDays(1), out range);
        }
        return Set(null, null, out range, false);
    }

    private static bool TryResolveThisWeekday(string query, DateOnly today, out AssistantQueryDateRange range, out bool ambiguous)
    {
        range = new(null, null);
        ambiguous = false;
        if (AmbiguousWeekday.IsMatch(query)) { ambiguous = true; return false; }
        var match = ThisWeekday.Match(query);
        if (!match.Success) return false;
        var weekdayText = match.Groups["weekday"].Success ? match.Groups["weekday"].Value : match.Groups["weekday2"].Value;
        if (!TryDayOfWeek(weekdayText, out var target)) { ambiguous = true; return false; }
        var monday = StartOfWeek(today);
        var date = monday.AddDays(((int)target + 6) % 7);
        range = new(date, date);
        return true;
    }

    private static bool TryResolveRollingWindow(string query, DateOnly today, out AssistantQueryDateRange range, out bool ambiguous)
    {
        range = new(null, null);
        ambiguous = false;
        var match = RollingWindow.Match(query);
        if (!match.Success) return false;
        if (!TryParseCount(match.Groups["count"].Value, out var count)) { ambiguous = true; return true; }
        var direction = match.Groups["direction"].Value;
        var unit = match.Groups["unit"].Value;
        var future = direction is "next" or "upcoming" or "proximos" or "proximas" or "siguientes";
        var past = direction is "last" or "past" or "previous" or "ultimos" or "ultimas";
        if (!future && !past) { ambiguous = true; return true; }

        var unitKind = GetUnit(unit);
        if (unitKind == RelativeUnit.Day)
        {
            if (count > MaximumRollingDays) { ambiguous = true; return true; }
            range = future
                ? new(today.AddDays(1), today.AddDays(count))
                : new(today.AddDays(1 - count), today);
            return true;
        }
        if (unitKind == RelativeUnit.Week)
        {
            if (count > 520) { ambiguous = true; return true; }
            var days = checked(count * 7);
            range = future
                ? new(today.AddDays(1), today.AddDays(days))
                : new(today.AddDays(1 - days), today);
            return true;
        }
        if (unitKind == RelativeUnit.Month)
        {
            if (count > 120) { ambiguous = true; return true; }
            range = future
                ? new(today.AddDays(1), today.AddMonths(count))
                : new(today.AddMonths(-count), today);
            return true;
        }
        if (unitKind == RelativeUnit.Year)
        {
            if (count > 10) { ambiguous = true; return true; }
            range = future
                ? new(today.AddDays(1), today.AddYears(count))
                : new(today.AddYears(-count), today);
            return true;
        }
        ambiguous = true;
        return true;
    }

    private static bool TryResolveRelativePoint(string query, DateOnly today, out AssistantQueryDateRange range, out bool ambiguous)
    {
        range = new(null, null);
        ambiguous = false;
        var match = RelativePoint.Match(query);
        if (!match.Success) return false;
        var countText = match.Groups["count"].Success ? match.Groups["count"].Value : match.Groups["count2"].Value;
        var unitText = match.Groups["unit"].Success ? match.Groups["unit"].Value : match.Groups["unit2"].Value;
        if (!TryParseCount(countText, out var count)) { ambiguous = true; return true; }
        var unit = GetUnit(unitText);
        var phrase = match.Value;
        var ago = phrase.Contains("hace", StringComparison.Ordinal) || phrase.Contains("ago", StringComparison.Ordinal);
        try
        {
            var gapLookback = Regex.IsMatch(query, @"\b(no\s+activity|without\s+activity|no\s+visits?|sin\s+actividad|sin\s+visitas|no\s+visitados?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) &&
                Regex.IsMatch(phrase, @"^(in|within|en|dentro\s+de)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (gapLookback)
            {
                var rangeStart = unit switch
                {
                    RelativeUnit.Day => today.AddDays(1 - count),
                    RelativeUnit.Week => today.AddDays(1 - checked(count * 7)),
                    RelativeUnit.Month => today.AddMonths(-count),
                    RelativeUnit.Year => today.AddYears(-count),
                    _ => throw new ArgumentOutOfRangeException(nameof(unitText))
                };
                range = new(rangeStart, today);
                return true;
            }
            var date = unit switch
            {
                RelativeUnit.Day => today.AddDays(ago ? -count : count),
                RelativeUnit.Week => today.AddDays((ago ? -1 : 1) * checked(count * 7)),
                RelativeUnit.Month => today.AddMonths((ago ? -1 : 1) * count),
                RelativeUnit.Year => today.AddYears((ago ? -1 : 1) * count),
                _ => throw new ArgumentOutOfRangeException(nameof(unitText))
            };
            range = new(date, date);
            return true;
        }
        catch (ArgumentOutOfRangeException) { ambiguous = true; return true; }
    }

    private static bool TryResolveExplicitDate(string query, out AssistantQueryDateRange range, out bool ambiguous)
    {
        range = new(null, null);
        ambiguous = false;
        var expressions = FindDateExpressions(query, out ambiguous);
        if (ambiguous) return false;
        if (expressions.Count == 0) return false;

        if (expressions.Count > 1)
        {
            if (!BetweenRange.IsMatch(query)) { ambiguous = true; return false; }
            range = new(expressions[0].From, expressions[^1].To);
            if (HasNamedPeriod(query)) ambiguous = true;
            return !ambiguous;
        }

        var expression = expressions[0];
        if (HasNamedPeriod(query)) { ambiguous = true; return false; }
        if (WeekOfDate.IsMatch(query))
        {
            var monday = StartOfWeek(expression.From);
            range = new(monday, monday.AddDays(6));
            return true;
        }
        if (BeforeDate.IsMatch(query))
        {
            range = new(null, expression.From.AddDays(-1));
            return true;
        }
        if (AfterDate.IsMatch(query))
        {
            range = new(expression.To.AddDays(1), null);
            return true;
        }
        if (SinceDate.IsMatch(query))
        {
            range = new(expression.From, null);
            return true;
        }
        if (UntilDate.IsMatch(query))
        {
            range = new(null, expression.To);
            return true;
        }
        range = new(expression.From, expression.To);
        return true;
    }

    private static List<AbsoluteDateExpression> FindDateExpressions(string query, out bool ambiguous)
    {
        ambiguous = false;
        var matches = IsoDate.Matches(query).Cast<Match>()
            .Concat(NumericDate.Matches(query).Cast<Match>())
            .Concat(NamedDate.Matches(query).Cast<Match>())
            .OrderBy(match => match.Index)
            .ToArray();
        var expressions = new List<AbsoluteDateExpression>();
        var lastEnd = -1;
        foreach (var match in matches)
        {
            if (match.Index < lastEnd) continue;
            if (!TryParseDateExpression(match.Value, out var expression, out var matchAmbiguous))
            {
                if (matchAmbiguous) ambiguous = true;
                continue;
            }
            expressions.Add(expression);
            lastEnd = match.Index + match.Length;
        }
        if (expressions.Count > 2) ambiguous = true;
        return expressions;
    }

    private static bool TryParseDateExpression(string value, out AbsoluteDateExpression expression, out bool ambiguous)
    {
        expression = default;
        ambiguous = false;
        if (DateOnly.TryParseExact(value, "yyyy-M-d", CultureInfo.InvariantCulture, DateTimeStyles.None, out var iso) ||
            DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out iso))
        {
            expression = new(iso, iso);
            return true;
        }

        var numeric = Regex.Match(value, @"^(?<first>\d{1,2})[/.](?<second>\d{1,2})[/.](?<year>\d{4})$", RegexOptions.CultureInvariant);
        if (numeric.Success)
        {
            var first = int.Parse(numeric.Groups["first"].Value, CultureInfo.InvariantCulture);
            var second = int.Parse(numeric.Groups["second"].Value, CultureInfo.InvariantCulture);
            var year = int.Parse(numeric.Groups["year"].Value, CultureInfo.InvariantCulture);
            if (first <= 12 && second <= 12 && first != second)
            {
                ambiguous = true;
                return false;
            }
            var month = first > 12 ? second : second > 12 ? first : first;
            var day = first > 12 ? first : second > 12 ? second : first;
            try
            {
                var date = new DateOnly(year, month, day);
                expression = new(date, date);
                return true;
            }
            catch (ArgumentOutOfRangeException) { ambiguous = true; return false; }
        }

        if (!DateTime.TryParse(value, SpanishCulture, DateTimeStyles.None, out var parsed) &&
            !DateTime.TryParse(value, EnglishCulture, DateTimeStyles.None, out parsed))
        {
            ambiguous = true;
            return false;
        }
        var normalized = Normalize(value);
        if (!Regex.IsMatch(normalized, @"\b\d{4}\b", RegexOptions.CultureInvariant))
        {
            ambiguous = true;
            return false;
        }
        var hasDay = Regex.IsMatch(normalized, @"\b\d{1,2}\b", RegexOptions.CultureInvariant);
        if (hasDay)
        {
            var date = DateOnly.FromDateTime(parsed);
            expression = new(date, date);
        }
        else
        {
            var monthStart = new DateOnly(parsed.Year, parsed.Month, 1);
            expression = new(monthStart, LastOfMonth(monthStart));
        }
        return true;
    }

    private static bool HasNamedPeriod(string query) =>
        Matches(query, @"\b(?:this|current|next|last|previous|upcoming|esta|este|actual|siguiente|proximo|proxima|pasada|pasado|anterior)\s+(?:week|semana|month|mes|quarter|trimestre|year|ano)\b") ||
        Matches(query, @"\b(?:week|semana|month|mes|quarter|trimestre|year|ano)\s+(?:que\s+viene|pasado|pasada|anterior|siguiente)\b");

    private static bool HasUnresolvedTemporalCue(string normalizedQuery) => TemporalCue.IsMatch(normalizedQuery) ||
        Matches(normalizedQuery, @"\b(?:el|dia|on|by|before|after|until|para|antes\s+de|hasta\s+el)\s+\d{1,2}\s+(?:de\s+)?" + MonthPattern + @"\b") ||
        Matches(normalizedQuery, @"\b(?:between|from|before|after|since|until|entre|desde|antes|despues|hasta|del|para|during|en|durante)\b.*\b" + MonthPattern + @"\b") ||
        Matches(normalizedQuery, @"\b(?:on|by|due|for|vence|el|para|antes\s+del?|hasta\s+el)\s+\d{1,2}(?:[/.]\d{1,2}(?:[/.]\d{2,4})?)?\b") ||
        Matches(normalizedQuery, @"\b(?:by|due|on|para|vence|el|hasta)\s+(?:monday|tuesday|wednesday|thursday|friday|saturday|sunday|lunes|martes|miercoles|jueves|viernes|sabado|domingo)\b") ||
        Matches(normalizedQuery, @"\b(monday|tuesday|wednesday|thursday|friday|saturday|sunday|lunes|martes|miercoles|jueves|viernes|sabado|domingo)\b") ||
        Matches(normalizedQuery, @"\b(?:this|este|esta|next|last|proximo|proxima|pasado|pasada|siguiente)\s+(?:friday|monday|tuesday|wednesday|thursday|saturday|sunday|lunes|martes|miercoles|jueves|viernes|sabado|domingo)\b") ||
        Matches(normalizedQuery, @"\b(?:monday|tuesday|wednesday|thursday|friday|saturday|sunday|lunes|martes|miercoles|jueves|viernes|sabado|domingo)\s+(?:que\s+viene|next|of\s+next\s+week|de\s+la\s+proxima\s+semana)\b") ||
        Matches(normalizedQuery, @"\bq[1-4]\s+\d{4}\b") ||
        Matches(normalizedQuery, @"\b(?:on|by|before|until|el|para|antes\s+de|hasta\s+el)\s+\d{1,2}[/.]\d{1,2}(?:[/.]\d{2,4})?\b");

    private static bool HasAmbiguousSubperiod(string query) =>
        Matches(query, @"\b(first|second|early|late|middle|mid|primera|segundo|segunda|principios|finales|mediados)\b.*\b(week|semana|month|mes|quarter|trimestre|year|ano)\b") ||
        Matches(query, @"\b(?:week|semana|month|mes)\s+of\s+the\s+(?:first|second|last|primera|segunda|ultima)\s+part\b");

    private static bool TryDayOfWeek(string value, out DayOfWeek day) => Normalize(value) switch
    {
        "monday" or "lunes" => Set(DayOfWeek.Monday, out day),
        "tuesday" or "martes" => Set(DayOfWeek.Tuesday, out day),
        "wednesday" or "miercoles" => Set(DayOfWeek.Wednesday, out day),
        "thursday" or "jueves" => Set(DayOfWeek.Thursday, out day),
        "friday" or "viernes" => Set(DayOfWeek.Friday, out day),
        "saturday" or "sabado" => Set(DayOfWeek.Saturday, out day),
        "sunday" or "domingo" => Set(DayOfWeek.Sunday, out day),
        _ => Set(default(DayOfWeek), out day, false)
    };

    private static bool TryParseCount(string value, out int count) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out count) || NumberWords.TryGetValue(value, out count);

    private static RelativeUnit GetUnit(string value) => Normalize(value) switch
    {
        "day" or "days" or "dia" or "dias" => RelativeUnit.Day,
        "week" or "weeks" or "semana" or "semanas" => RelativeUnit.Week,
        "month" or "months" or "mes" or "meses" => RelativeUnit.Month,
        "year" or "years" or "ano" or "anos" => RelativeUnit.Year,
        _ => RelativeUnit.Unknown
    };

    private static DateOnly StartOfWeek(DateOnly date) => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));
    private static DateOnly FirstOfMonth(DateOnly date) => new(date.Year, date.Month, 1);
    private static DateOnly LastOfMonth(DateOnly date) => FirstOfMonth(date).AddMonths(1).AddDays(-1);
    private static DateOnly FirstOfQuarter(DateOnly date) => new(date.Year, ((date.Month - 1) / 3 * 3) + 1, 1);

    private static AssistantQueryDateRange? ResolveCalendarPeriod(
        AssistantQueryTemporalUnit unit,
        AssistantQueryTemporalDirection direction,
        DateOnly today)
    {
        if (direction is not (AssistantQueryTemporalDirection.CURRENT or AssistantQueryTemporalDirection.PREVIOUS or AssistantQueryTemporalDirection.NEXT))
            return null;
        var offset = direction switch
        {
            AssistantQueryTemporalDirection.PREVIOUS => -1,
            AssistantQueryTemporalDirection.NEXT => 1,
            _ => 0
        };
        return unit switch
        {
            AssistantQueryTemporalUnit.DAY => new(today.AddDays(offset), today.AddDays(offset)),
            AssistantQueryTemporalUnit.WEEK => CalendarWeek(today, offset),
            AssistantQueryTemporalUnit.MONTH => CalendarMonth(today, offset),
            AssistantQueryTemporalUnit.QUARTER => CalendarQuarter(today, offset),
            AssistantQueryTemporalUnit.YEAR => CalendarYear(today, offset),
            _ => null
        };
    }

    private static AssistantQueryDateRange CalendarWeek(DateOnly today, int offset)
    {
        var first = StartOfWeek(today).AddDays(offset * 7);
        return new(first, first.AddDays(6));
    }

    private static AssistantQueryDateRange CalendarMonth(DateOnly today, int offset)
    {
        var first = FirstOfMonth(today).AddMonths(offset);
        return new(first, LastOfMonth(first));
    }

    private static AssistantQueryDateRange CalendarQuarter(DateOnly today, int offset)
    {
        var first = FirstOfQuarter(today).AddMonths(offset * 3);
        return new(first, first.AddMonths(3).AddDays(-1));
    }

    private static AssistantQueryDateRange CalendarYear(DateOnly today, int offset)
    {
        var year = today.Year + offset;
        return new(new DateOnly(year, 1, 1), new DateOnly(year, 12, 31));
    }

    private static AssistantQueryDateRange ResolveRollingWindow(
        AssistantQueryTemporalUnit unit,
        AssistantQueryTemporalDirection direction,
        int amount,
        DateOnly today)
    {
        var isFuture = direction == AssistantQueryTemporalDirection.FUTURE;
        var from = unit switch
        {
            AssistantQueryTemporalUnit.DAY => isFuture ? today.AddDays(1) : today.AddDays(1 - amount),
            AssistantQueryTemporalUnit.WEEK => isFuture ? today.AddDays(1) : today.AddDays(1 - checked(amount * 7)),
            AssistantQueryTemporalUnit.MONTH => isFuture ? today.AddDays(1) : today.AddMonths(-amount),
            AssistantQueryTemporalUnit.QUARTER => isFuture ? today.AddDays(1) : today.AddMonths(-checked(amount * 3)),
            AssistantQueryTemporalUnit.YEAR => isFuture ? today.AddDays(1) : today.AddYears(-amount),
            _ => throw new ArgumentOutOfRangeException(nameof(unit))
        };
        var to = unit switch
        {
            AssistantQueryTemporalUnit.DAY => isFuture ? today.AddDays(amount) : today,
            AssistantQueryTemporalUnit.WEEK => isFuture ? today.AddDays(checked(amount * 7)) : today,
            AssistantQueryTemporalUnit.MONTH => isFuture ? today.AddMonths(amount) : today,
            AssistantQueryTemporalUnit.QUARTER => isFuture ? today.AddMonths(checked(amount * 3)) : today,
            AssistantQueryTemporalUnit.YEAR => isFuture ? today.AddYears(amount) : today,
            _ => throw new ArgumentOutOfRangeException(nameof(unit))
        };
        return new(from, to);
    }

    private static AssistantQueryDateRangeResolution ResolveModification(
        AssistantQueryTemporalIntent temporal,
        AssistantQueryConversationContext? previous,
        DateOnly today)
    {
        if (previous is null || previous.RangeKind == AssistantQueryRangeKind.NONE ||
            temporal.Operation is not { } operation || temporal.Unit is not { } unit ||
            temporal.Amount is not { } amount || !IsValidAmount(unit, amount))
            return AssistantQueryDateRangeResolution.Unresolved;

        var direction = temporal.Direction switch
        {
            AssistantQueryTemporalDirection.PAST => AssistantQueryTemporalDirection.PAST,
            AssistantQueryTemporalDirection.FUTURE => AssistantQueryTemporalDirection.FUTURE,
            _ => previous.RangeDirection is AssistantQueryTemporalDirection.PAST or AssistantQueryTemporalDirection.FUTURE
                ? previous.RangeDirection
                : previous.Intent is AssistantQueryIntent.PENDING_COMMITMENTS or AssistantQueryIntent.UPCOMING_ACTIVITIES
                    ? AssistantQueryTemporalDirection.FUTURE
                    : AssistantQueryTemporalDirection.PAST
        };

        if (operation == AssistantQueryTemporalOperation.SHIFT)
        {
            var delta = direction == AssistantQueryTemporalDirection.PAST ? -amount : amount;
            var shifted = new AssistantQueryDateRange(
                previous.FromDate is { } oldFrom ? AddUnits(oldFrom, unit, delta) : null,
                previous.ToDate is { } oldTo ? AddUnits(oldTo, unit, delta) : null);
            return IsValidRange(shifted, today)
                ? Resolved(shifted, new AssistantQueryAppliedPeriod(AssistantQueryRangeKind.MODIFIED_RANGE,
                    direction, unit, amount, shifted.FromInclusive, shifted.ToInclusive))
                : AssistantQueryDateRangeResolution.Unresolved;
        }

        var edge = temporal.Edge ?? (operation == AssistantQueryTemporalOperation.SET_END || direction == AssistantQueryTemporalDirection.FUTURE
            ? AssistantQueryTemporalEdge.END
            : AssistantQueryTemporalEdge.START);
        if (edge == AssistantQueryTemporalEdge.BOTH ||
            operation == AssistantQueryTemporalOperation.SET_END && edge != AssistantQueryTemporalEdge.END)
            return AssistantQueryDateRangeResolution.Unresolved;

        DateOnly? from = previous.FromDate;
        DateOnly? to = previous.ToDate;
        if (operation == AssistantQueryTemporalOperation.SET_END)
        {
            to = AddUnits(today, unit, direction == AssistantQueryTemporalDirection.PAST ? -amount : amount);
        }
        else if (operation is AssistantQueryTemporalOperation.EXPAND_BY or AssistantQueryTemporalOperation.SHRINK_BY)
        {
            var change = operation == AssistantQueryTemporalOperation.EXPAND_BY ? amount : -amount;
            if (edge == AssistantQueryTemporalEdge.END && to is { } end)
                to = AddUnits(end, unit, change);
            else if (edge == AssistantQueryTemporalEdge.START && from is { } start)
                from = AddUnits(start, unit, -change);
            else
                return AssistantQueryDateRangeResolution.Unresolved;
        }
        else if (edge == AssistantQueryTemporalEdge.END)
        {
            if (from is null) return AssistantQueryDateRangeResolution.Unresolved;
            var requestedEnd = AddUnits(from.Value, unit, amount).AddDays(-1);
            to = operation == AssistantQueryTemporalOperation.EXPAND
                ? to is { } oldEnd ? (oldEnd > requestedEnd ? oldEnd : requestedEnd) : requestedEnd
                : to is { } currentEnd ? (currentEnd < requestedEnd ? currentEnd : requestedEnd) : requestedEnd;
        }
        else
        {
            if (to is null) return AssistantQueryDateRangeResolution.Unresolved;
            var requestedStart = AddUnits(to.Value, unit, -amount).AddDays(1);
            from = operation == AssistantQueryTemporalOperation.EXPAND
                ? from is { } oldStart ? (oldStart < requestedStart ? oldStart : requestedStart) : requestedStart
                : from is { } currentStart ? (currentStart > requestedStart ? currentStart : requestedStart) : requestedStart;
        }

        var modified = new AssistantQueryDateRange(from, to);
        var resultingDirection = edge == AssistantQueryTemporalEdge.END
            ? AssistantQueryTemporalDirection.FUTURE
            : AssistantQueryTemporalDirection.PAST;
        return IsValidRange(modified, today)
            ? Resolved(modified, new AssistantQueryAppliedPeriod(AssistantQueryRangeKind.MODIFIED_RANGE,
                resultingDirection, unit, amount, modified.FromInclusive, modified.ToInclusive))
            : AssistantQueryDateRangeResolution.Unresolved;
    }

    private static bool IsValidAmount(AssistantQueryTemporalUnit unit, int amount) => amount > 0 && (unit switch
    {
        AssistantQueryTemporalUnit.DAY => amount <= MaximumRollingDays,
        AssistantQueryTemporalUnit.WEEK => amount <= 520,
        AssistantQueryTemporalUnit.MONTH => amount <= 120,
        AssistantQueryTemporalUnit.QUARTER => amount <= 40,
        AssistantQueryTemporalUnit.YEAR => amount <= 10,
        _ => false
    });

    private static DateOnly AddUnits(DateOnly date, AssistantQueryTemporalUnit unit, int amount) => unit switch
    {
        AssistantQueryTemporalUnit.DAY => date.AddDays(amount),
        AssistantQueryTemporalUnit.WEEK => date.AddDays(checked(amount * 7)),
        AssistantQueryTemporalUnit.MONTH => date.AddMonths(amount),
        AssistantQueryTemporalUnit.QUARTER => date.AddMonths(checked(amount * 3)),
        AssistantQueryTemporalUnit.YEAR => date.AddYears(amount),
        _ => throw new ArgumentOutOfRangeException(nameof(unit))
    };

    private static AssistantQueryTemporalDirection? ContextDirection(AssistantQueryTemporalDirection direction) => direction switch
    {
        AssistantQueryTemporalDirection.CURRENT => AssistantQueryTemporalDirection.CURRENT,
        AssistantQueryTemporalDirection.PREVIOUS or AssistantQueryTemporalDirection.PAST => AssistantQueryTemporalDirection.PAST,
        AssistantQueryTemporalDirection.NEXT or AssistantQueryTemporalDirection.FUTURE => AssistantQueryTemporalDirection.FUTURE,
        _ => null
    };

    private static bool IsValidRange(AssistantQueryDateRange range, DateOnly today)
    {
        if (range.FromInclusive is { Year: < 1900 or > 9998 } || range.ToInclusive is { Year: < 1900 or > 9998 }) return false;
        if (range.FromInclusive is { } from && range.ToInclusive is { } to && from > to) return false;
        if (range.FromInclusive is { } boundedFrom && Math.Abs((long)today.DayNumber - boundedFrom.DayNumber) > MaximumRollingDays) return false;
        if (range.ToInclusive is { } boundedTo && Math.Abs((long)boundedTo.DayNumber - today.DayNumber) > MaximumRollingDays) return false;
        if (range.FromInclusive is { } start && range.ToInclusive is { } end && end.DayNumber - start.DayNumber >= MaximumRollingDays) return false;
        return true;
    }

    private static AssistantQueryDateRangeResolution Resolved(AssistantQueryDateRange range) =>
        AssistantQueryDateRangeResolution.Resolved(range.FromInclusive, range.ToInclusive);

    private static AssistantQueryDateRangeResolution Resolved(AssistantQueryDateRange range, AssistantQueryAppliedPeriod appliedPeriod) =>
        AssistantQueryDateRangeResolution.Resolved(range, appliedPeriod);

    private static bool Set(DateOnly? from, DateOnly? to, out AssistantQueryDateRange range, bool result = true)
    {
        range = new(from, to);
        return result;
    }

    private static bool Set(DayOfWeek value, out DayOfWeek result, bool success = true)
    {
        result = value;
        return success;
    }

    private static bool Matches(string value, string pattern) => Regex.IsMatch(value, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string Normalize(string value)
    {
        var decomposed = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
                builder.Append(char.ToLowerInvariant(character));
        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    private readonly record struct AbsoluteDateExpression(DateOnly From, DateOnly To);
    private enum RelativeUnit { Unknown, Day, Week, Month, Year }
}
