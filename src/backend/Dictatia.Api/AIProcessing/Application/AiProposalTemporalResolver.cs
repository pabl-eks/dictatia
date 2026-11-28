using System.Globalization;
using System.Text.RegularExpressions;
using Dictatia.Api.Recordings.Application;

namespace Dictatia.Api.AIProcessing.Application;

public sealed record AiProposalTemporalResolution(DateOnly? Date, string? Basis, string Interpretation, DateOnly? BoundaryDate,
    TimeOnly? Time = null, string? WarningCode = null, DateOnly? AlternativeDateLocal = null,
    DateOnly? ReferenceDateLocal = null, bool ContextualMonthYear = false,
    string? Confidence = null, string? DateKind = null, string? Explanation = null, string? ReferenceSource = null,
    IReadOnlyList<AiProposalTemporalExplanation>? ExplanationMessages = null)
{
    internal AiProposalTemporalResolution Explain(string code, string legacyExplanation, int? days = null) => this with
    {
        Explanation = Explanation is null ? legacyExplanation : $"{Explanation} {legacyExplanation}",
        ExplanationMessages = [.. ExplanationMessages ?? [], new(code, days)]
    };
}
public sealed record AiProposalActivityTimeSuggestion(string OriginalText, string Evidence, string Role, TimeOnly Time, string Basis);

/// <summary>Parses the small, conservative temporal grammar used by private proposal projection.</summary>
public static class AiProposalTemporalResolver
{
    private static readonly Regex IsoDate = new(@"(?<!\d)(?<date>\d{4}-\d{2}-\d{2})(?!\d)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex WrittenDate = new(@"(?i)(?<day>\d{1,2})\s+de\s+(?<month>enero|febrero|marzo|abril|mayo|junio|julio|agosto|septiembre|setiembre|octubre|noviembre|diciembre)\s+de\s+(?<year>\d{4})", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex YearlessWrittenDate = new(@"(?i)(?<!\d)(?<day>\d{1,2})\s+de\s+(?<month>enero|febrero|marzo|abril|mayo|junio|julio|agosto|septiembre|setiembre|octubre|noviembre|diciembre)(?!\s+de\s+\d{4})", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex FullYearDateInEvidence = new(@"(?i)(?<!\d)(?:\d{4}-\d{2}-\d{2}|\d{1,2}\s+de\s+(?:enero|febrero|marzo|abril|mayo|junio|julio|agosto|septiembre|setiembre|octubre|noviembre|diciembre)\s+de\s+\d{4})(?!\d)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SupportedRelativeDuration = new(@"(?i)\b(?<bound>antes\s+de|dentro\s+de|en|within|in)\s+(?<amount>\d+|una?|uno|dos|tres|cuatro|cinco|seis|siete|ocho|nueve|diez|once|doce|trece|catorce|quince|diecis(?:e|\u00e9)is|diecisiete|dieciocho|diecinueve|veinte|veintiuno|veintid(?:o|\u00f3)s|veintitr(?:e|\u00e9)s|veinticuatro|veinticinco|veintis(?:e|\u00e9)is|veintisiete|veintiocho|veintinueve|treinta)\s+(?<unit>minutos?|horas?|d[i\u00ed]as?|semanas?|mes(?:es)?)\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex NumericTime = new(@"(?<!\d)(?<hour>\d{1,2}):(?<minute>[0-5]\d)(?!\d)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SpokenTime = new(@"(?i)\b(?:a\s+las?|sobre\s+las?)\s+(?<hour>\d{1,2}|una?|un|dos|tres|cuatro|cinco|seis|siete|ocho|nueve|diez|once|doce)(?:\s+y\s+(?<fraction>media|cuarto))?(?:\s+de\s+la\s+(?<period>ma\u00f1ana|tarde|noche|madrugada))?\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex TimeOnlyReference = new(@"(?i)^\s*(?:(?:(?:a\s+las?|sobre\s+las?)\s+)?\d{1,2}:[0-5]\d|(?:(?:a\s+las?|sobre\s+las?)\s+)?(?:\d{1,2}|una?|un|dos|tres|cuatro|cinco|seis|siete|ocho|nueve|diez|once|doce)(?:\s+y\s+(?:media|cuarto)|\s+de\s+la\s+(?:ma\u00f1ana|tarde|noche|madrugada)))\s*[.,;!?]?\s*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ActivityStartCue = new(@"(?i)\b(?:ha\s+)?(?:comenzado|empezado|iniciado|comenz[o\u00f3]|empez[o\u00f3]|inici[o\u00f3]|started|began)\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ActivityEndCue = new(@"(?i)\b(?:ha\s+)?(?:terminado|finalizado|concluido|acabado|termin[o\u00f3]|finaliz[o\u00f3]|concluy[o\u00f3]|acab[o\u00f3]|ended|finished)\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex BeforeBoundary = new(@"(?i)\bantes\s+(?:del|de)\s+(?:d[ií]a\s+)?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex InclusiveBoundary = new(@"(?i)\b(?:hasta\s+(?:el\s+)?|como\s+m[aá]ximo\s+(?:el\s+)?|a\s+m[aá]s\s+tardar\s+(?:el\s+)?)(?:d[ií]a\s+)?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Weekday = new(@"(?i)\b(lunes|martes|mi(?:e|\u00e9)rcoles|jueves|viernes|s(?:a|\u00e1)bado|domingo)\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex RelativeDay = new(@"(?i)\b(?<day>the\s+day\s+before\s+yesterday|pasado\s+ma\u00f1ana|day\s+after\s+tomorrow|anteayer|yesterday|tomorrow|today|hoy|ayer|ma\u00f1ana)\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex AfterBoundary = new(@"(?i)\b(?:despu[e\u00e9]s\s+de|posterior\s+a|after|following)\s+(?:el\s+)?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex InclusiveAfterBoundary = new(@"(?i)\b(?:a\s+partir\s+de|desde|no\s+antes\s+de|on\s+or\s+after)\s+(?:el\s+)?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly IReadOnlyDictionary<string, int> Months = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
    {
        ["enero"] = 1,
        ["febrero"] = 2,
        ["marzo"] = 3,
        ["abril"] = 4,
        ["mayo"] = 5,
        ["junio"] = 6,
        ["julio"] = 7,
        ["agosto"] = 8,
        ["septiembre"] = 9,
        ["setiembre"] = 9,
        ["octubre"] = 10,
        ["noviembre"] = 11,
        ["diciembre"] = 12
    };
    private static readonly IReadOnlyDictionary<string, DayOfWeek> Weekdays = new Dictionary<string, DayOfWeek>(StringComparer.OrdinalIgnoreCase)
    {
        ["lunes"] = DayOfWeek.Monday,
        ["martes"] = DayOfWeek.Tuesday,
        ["miércoles"] = DayOfWeek.Wednesday,
        ["miercoles"] = DayOfWeek.Wednesday,
        ["jueves"] = DayOfWeek.Thursday,
        ["viernes"] = DayOfWeek.Friday,
        ["sábado"] = DayOfWeek.Saturday,
        ["sabado"] = DayOfWeek.Saturday,
        ["domingo"] = DayOfWeek.Sunday
    };

    public static AiProposalTemporalResolution Resolve(string text, string evidence, string certainty, Guid clipId,
        string timeZoneId, IReadOnlyList<PrivateNoteClipCaptureTime> captureTimes, DateTimeOffset? systemNowUtc = null,
        DateOnly? activityDateReference = null, string? activityDateReferenceSource = null) =>
        ResolveForReview(text, evidence, certainty, clipId, null, timeZoneId, captureTimes, systemNowUtc,
            activityDateReference, activityDateReferenceSource);

    public static AiProposalTemporalResolution Resolve(string text, string evidence, string certainty, Guid clipId,
        AiTemporalInterpretation temporal, string timeZoneId, IReadOnlyList<PrivateNoteClipCaptureTime> captureTimes,
        DateTimeOffset? systemNowUtc = null, DateOnly? activityDateReference = null, string? activityDateReferenceSource = null) =>
        ResolveForReview(text, evidence, certainty, clipId, temporal, timeZoneId, captureTimes, systemNowUtc,
            activityDateReference, activityDateReferenceSource);

    private static AiProposalTemporalResolution ResolveForReview(string text, string evidence, string certainty, Guid clipId,
        AiTemporalInterpretation? temporal, string timeZoneId, IReadOnlyList<PrivateNoteClipCaptureTime> captureTimes,
        DateTimeOffset? systemNowUtc, DateOnly? activityReference, string? activityReferenceSource)
    {
        if (certainty is not ("EXPLICIT" or "INFERRED" or "UNCERTAIN") || string.IsNullOrWhiteSpace(text) ||
            !evidence.Contains(text, StringComparison.OrdinalIgnoreCase)) return Unresolved();
        var hasReference = TryGetCaptureLocalDate(clipId, timeZoneId, captureTimes, systemNowUtc, activityReference,
            out var reference, out var referenceBasis);
        var source = activityReference is not null ? activityReferenceSource ?? "ACTIVITY_DATE" : referenceBasis;
        AiProposalTemporalResolution result;
        try
        {
            if (temporal?.Kind == "TIME_OF_DAY")
            {
                if (temporal.TimeRole is not ("START" or "END") ||
                    !TryReadExplicitTime(text, evidence, temporal.TimeRole, out var time)) return Unresolved();
                result = new(null, "EXPLICIT_TIME", "TIME_OF_DAY", null, time,
                    DateKind: Regex.IsMatch(text, @"(?i)\b(sobre|aproximad)", RegexOptions.CultureInvariant) ? "APPROXIMATE" : "EXACT");
            }
            else if (temporal?.Kind != "DATE_RANGE" && TryParseDate(text, evidence, out var absolute, out var absoluteBasis))
            {
                var prefix = EvidencePrefixBeforeDate(evidence, absolute);
                var bound = BeforeBoundary.IsMatch(prefix) ? "BEFORE"
                    : InclusiveBoundary.IsMatch(prefix) || InclusiveCue(text) ? "ON_OR_BEFORE"
                    : AfterBoundary.IsMatch(prefix) ? "AFTER"
                    : InclusiveAfterBoundary.IsMatch(prefix) ? "ON_OR_AFTER" : "EXACT";
                result = Boundary(absolute, absoluteBasis!, bound);
                if (!WeekdayMatches(text, absolute))
                    result = result.Explain("absolute_weekday_conflict", "The spoken calendar date is retained, but its weekday differs. Review the date.") with
                    {
                        WarningCode = "temporal_cue_conflict"
                    };
            }
            else result = ResolveOperational(text, evidence, temporal, hasReference ? reference : null, referenceBasis);
        }
        catch (ArgumentOutOfRangeException) { return Unresolved(); }
        if (result.Date is null && result.Time is null) return result;
        var confidence = result.Confidence ?? (result.ContextualMonthYear ? "MEDIUM" : "HIGH");
        var kind = result.DateKind ?? (result.Basis == "EXPLICIT_ABSOLUTE" && result.Interpretation == "EXACT" || result.Time is not null ? "EXACT" : "CALCULATED");
        var dependsOnReference = result.ReferenceDateLocal is not null ||
            result.Basis?.StartsWith(referenceBasis + "_", StringComparison.Ordinal) == true;
        if (result.ExplanationMessages is null)
            result = kind == "EXACT" ? result.Explain("stated_in_source", "Stated in the source evidence.")
                : result.Interpretation == "BEFORE"
                    ? result.Explain("exclusive_boundary", "Exclusive boundary preserved; the CRM date is the previous calendar day.")
                    : result.Explain("calendar_day_calculation", "Calculated in the proposal timezone using calendar days.");
        if (dependsOnReference && (source.StartsWith("FILE_METADATA", StringComparison.Ordinal) ||
            source.StartsWith("SYSTEM_", StringComparison.Ordinal)))
        {
            if (confidence == "HIGH") confidence = "MEDIUM";
            result = source.StartsWith("FILE_METADATA", StringComparison.Ordinal)
                ? result.Explain("unverified_file_metadata", "Reference: unverified file modification metadata.")
                : result.Explain("upload_or_system_reference", "Reference: authorized upload/system fallback.");
        }
        if (certainty == "UNCERTAIN")
        {
            // Extraction uncertainty is not itself a red date signal. A clear
            // calendar interpretation remains useful, with its source caveat.
            if (confidence == "HIGH") confidence = "MEDIUM";
            result = result.Explain("uncertain_interpretation", "The source interpretation is uncertain; review this provisional value.");
        }
        if (result.WarningCode is not null) confidence = "LOW";
        return result with
        {
            Confidence = confidence,
            DateKind = kind,
            ReferenceSource = dependsOnReference ? source : null
        };
    }

    private static AiProposalTemporalResolution ResolveOperational(string text, string evidence, AiTemporalInterpretation? temporal,
        DateOnly? reference, string referenceBasis)
    {
        var period = Regex.Match(text, @"(?i)\bprimera\s+semana\s+de\s+(?<month>enero|febrero|marzo|abril|mayo|junio|julio|agosto|septiembre|setiembre|octubre|noviembre|diciembre)(?:\s+(?:de\s+)?(?<year>\d{4}))?\b", RegexOptions.CultureInvariant);
        var earlyNext = Regex.IsMatch(text, @"(?i)\bprincipios\s+del?\s+mes\s+(que\s+viene|siguiente|pr[oó]ximo)\b", RegexOptions.CultureInvariant);
        if (period.Success || earlyNext)
        {
            DateOnly month;
            var inferred = false;
            var conflictingYears = false;
            if (earlyNext)
            {
                if (reference is null) return Unresolved();
                month = new DateOnly(reference.Value.Year, reference.Value.Month, 1).AddMonths(1);
                inferred = true;
            }
            else
            {
                var monthNumber = Months[period.Groups["month"].Value];
                var years = FullYearDateInEvidence.Matches(evidence).Select(match => Regex.Match(match.Value, @"\d{4}").Value)
                    .Where(value => value.Length == 4).Distinct(StringComparer.Ordinal).ToArray();
                var year = period.Groups["year"].Success ? int.Parse(period.Groups["year"].Value, CultureInfo.InvariantCulture)
                    : years.Length == 1 ? int.Parse(years[0], CultureInfo.InvariantCulture)
                    : reference?.Year ?? 0;
                if (year == 0) return Unresolved();
                inferred = !period.Groups["year"].Success && years.Length != 1;
                conflictingYears = !period.Groups["year"].Success && years.Length > 1;
                if (inferred && reference is { } anchor && monthNumber < anchor.Month) year++;
                month = new DateOnly(year, monthNumber, 1);
            }
            var friday = month.AddDays(((int)DayOfWeek.Friday - (int)month.DayOfWeek + 7) % 7);
            var result = new AiProposalTemporalResolution(friday, "OPERATIONAL_CONVENTION", "APPROXIMATE_PERIOD", null,
                ReferenceDateLocal: inferred ? reference : null, ContextualMonthYear: inferred,
                WarningCode: conflictingYears ? "temporal_cue_conflict" : null,
                Confidence: conflictingYears ? "LOW" : earlyNext || friday.Day <= 4 ? "MEDIUM" : "HIGH", DateKind: "APPROXIMATE");
            if (earlyNext)
                return result.Explain("early_next_month", "Early next month: first Friday of the following month; an operational planning assumption.");
            return conflictingYears
                ? result.Explain("conflicting_years", "The evidence contains different years. The reference year is used provisionally for the first Friday; review the assumption.")
                : result.Explain("first_week_of_month", "First week of the stated month: first Friday inside that month; a period was spoken, not an exact agreed day.");
        }
        if (reference is not { } date) return Unresolved();
        var window = Regex.Match(text, @"(?i)\bdurante\s+las?\s+pr[oó]ximas?\s+(?<amount>dos|una|1|2)\s+semanas?\b", RegexOptions.CultureInvariant);
        if (window.Success)
        {
            var amount = window.Groups["amount"].Value is "dos" or "2" ? 2 : 1;
            var days = amount * 7;
            return new AiProposalTemporalResolution(date.AddDays(days), "OPERATIONAL_CONVENTION", "APPROXIMATE_PERIOD", null,
                ReferenceDateLocal: date, Confidence: "MEDIUM", DateKind: "APPROXIMATE")
                .Explain("operational_follow_up_window", $"End of the next {days} calendar-day window, used as an orientative follow-up date rather than a contractual deadline.", days);
        }
        var nextMonthDay = Regex.Match(text, @"(?i)\b(?:el\s+)?d[ií]a\s+(?<day>\d{1,2})\s+del?\s+mes\s+(que\s+viene|siguiente|pr[oó]ximo)\b", RegexOptions.CultureInvariant);
        if (nextMonthDay.Success)
        {
            var next = new DateOnly(date.Year, date.Month, 1).AddMonths(1);
            var day = int.Parse(nextMonthDay.Groups["day"].Value, CultureInfo.InvariantCulture);
            if (day < 1 || day > DateTime.DaysInMonth(next.Year, next.Month)) return Unresolved();
            return new AiProposalTemporalResolution(new DateOnly(next.Year, next.Month, day), "CONTEXTUAL_DATE", "EXACT", null,
                ReferenceDateLocal: date, ContextualMonthYear: true, Confidence: "HIGH")
                .Explain("day_in_following_month", "Spoken day in the following calendar month, including any year rollover.");
        }
        if (TryReadRelativeDayOffset(text, out var offset))
        {
            var result = Boundary(date.AddDays(offset), $"{referenceBasis}_RELATIVE", InclusiveCue(text) ? "ON_OR_BEFORE" : "EXACT")
                with
            { ReferenceDateLocal = date };
            if (TryReadWeekday(text, out var weekday) && Enum.TryParse<DayOfWeek>(weekday, true, out var expected) &&
                result.Date?.DayOfWeek != expected)
                return result.Explain("relative_weekday_conflict", "The relative day and spoken weekday disagree. The relative-day candidate is proposed for review.") with
                {
                    WarningCode = "temporal_cue_conflict",
                    AlternativeDateLocal = NextWeekday(date, expected)
                };
            return result;
        }
        if (TryReadRelativeDuration(text, out var amountValue, out var unit) &&
            TryAddRelativeDuration(date, amountValue, unit, out var relativeDate))
        {
            var phrasePosition = evidence.IndexOf(text, StringComparison.OrdinalIgnoreCase);
            var prefix = evidence[Math.Max(0, phrasePosition - 50)..phrasePosition];
            var inclusivePrefix = Regex.IsMatch(prefix, @"(?i)\b(como\s+tarde|a\s+m[aá]s\s+tardar|no\s+despu[eé]s\s+de)\s*$", RegexOptions.CultureInvariant);
            var bound = Regex.IsMatch(text, @"(?i)\bantes\s+de\b", RegexOptions.CultureInvariant) ? "BEFORE"
                : InclusiveCue(text) || inclusivePrefix ? "ON_OR_BEFORE" : "EXACT";
            var result = Boundary(relativeDate, $"{referenceBasis}_RELATIVE_DURATION", bound) with { ReferenceDateLocal = date };
            var partial = Regex.Match(text, @"(?i)\bd[ií]a\s+(?<day>\d{1,2})\b", RegexOptions.CultureInvariant);
            if (partial.Success && int.TryParse(partial.Groups["day"].Value, out var day) && day is >= 1 and <= 31 && relativeDate.Day != day)
            {
                if (!TryContextualDay(text, date, relativeDate, day, out var contextual))
                    return result.Explain("partial_day_unresolved", "The partial day cannot be placed reliably. The relative candidate remains proposed for review.") with
                    {
                        WarningCode = "day_context_unresolved",
                        Confidence = "LOW"
                    };
                return Boundary(contextual, $"{referenceBasis}_RELATIVE_DURATION", bound)
                    .Explain("day_duration_conflict", $"The spoken day of month suggests {contextual:yyyy-MM-dd}, while the relative duration gives {relativeDate:yyyy-MM-dd}. Month/year were completed from the reference context.") with
                {
                    WarningCode = "day_duration_conflict",
                    AlternativeDateLocal = relativeDate,
                    ReferenceDateLocal = date,
                    ContextualMonthYear = true,
                    Confidence = "LOW"
                };
            }
            return result;
        }
        if (TryReadWeekday(text, out var spokenWeekday) && Enum.TryParse<DayOfWeek>(spokenWeekday, true, out var dayOfWeek))
        {
            DateOnly weekdayDate;
            if (Regex.IsMatch(text, @"(?i)\b(pasado|anterior|last|previous)\b", RegexOptions.CultureInvariant))
            {
                var delta = ((int)date.DayOfWeek - (int)dayOfWeek + 7) % 7;
                weekdayDate = date.AddDays(delta == 0 ? -7 : -delta);
            }
            else if (Regex.IsMatch(text, @"(?i)\b(?:de\s+la\s+)?semana\s+(que\s+viene|siguiente|pr[oó]xima)\b", RegexOptions.CultureInvariant))
                weekdayDate = date.AddDays(-((int)date.DayOfWeek + 6) % 7 + 7 + ((int)dayOfWeek + 6) % 7);
            else weekdayDate = NextWeekday(date, dayOfWeek);
            return Boundary(weekdayDate, $"{referenceBasis}_WEEKDAY", InclusiveCue(text) ? "ON_OR_BEFORE" : "EXACT")
                .Explain("relative_weekday", "Relative weekday: the next matching weekday strictly after the reference, unless the source specifies a different week.") with
            {
                ReferenceDateLocal = date,
                Confidence = "MEDIUM"
            };
        }
        var incomplete = YearlessWrittenDate.Match(text);
        var dayOnly = Regex.Match(text, @"(?i)\bd[ií]a\s+(?<day>\d{1,2})\b", RegexOptions.CultureInvariant);
        if (incomplete.Success || dayOnly.Success)
        {
            var day = int.Parse((incomplete.Success ? incomplete : dayOnly).Groups["day"].Value, CultureInfo.InvariantCulture);
            var month = incomplete.Success ? Months[incomplete.Groups["month"].Value] : date.Month;
            var past = temporal?.Target != "COMMITMENT" && Regex.IsMatch(evidence, @"(?i)\b(visit[eé]|visitamos|habl[eé]|pasado|anterior)\b", RegexOptions.CultureInvariant);
            var year = date.Year;
            if (incomplete.Success && (past ? month > date.Month : month < date.Month)) year += past ? -1 : 1;
            if (day < 1 || day > DateTime.DaysInMonth(year, month)) return Unresolved();
            var candidate = new DateOnly(year, month, day);
            if (!incomplete.Success && (past ? candidate > date : candidate < date))
            {
                var monthStart = new DateOnly(candidate.Year, candidate.Month, 1).AddMonths(past ? -1 : 1);
                if (day > DateTime.DaysInMonth(monthStart.Year, monthStart.Month)) return Unresolved();
                candidate = new DateOnly(monthStart.Year, monthStart.Month, day);
            }
            return Boundary(candidate, "CONTEXTUAL_DATE", InclusiveCue(text) ? "ON_OR_BEFORE" : "EXACT")
                .Explain("contextual_calendar_components", "Missing calendar components were completed from the Activity/reference date and the action's temporal direction; review the contextual assumption.") with
            {
                ReferenceDateLocal = date,
                ContextualMonthYear = true,
                Confidence = "MEDIUM"
            };
        }
        return Unresolved();
    }

    private static bool InclusiveCue(string text) => Regex.IsMatch(text,
        @"(?i)\b(como\s+tarde|a\s+m[aá]s\s+tardar|no\s+despu[eé]s\s+de|como\s+m[aá]ximo)\b", RegexOptions.CultureInvariant);

    private static DateOnly NextWeekday(DateOnly date, DayOfWeek weekday)
    {
        var delta = ((int)weekday - (int)date.DayOfWeek + 7) % 7;
        return date.AddDays(delta == 0 ? 7 : delta);
    }

    private static AiProposalTemporalResolution Boundary(DateOnly date, string basis, string constraint) => constraint switch
    {
        "BEFORE" => new(date.AddDays(-1), basis, "BEFORE", date),
        "ON_OR_BEFORE" => new(date, basis, "ON_OR_BEFORE", date),
        "AFTER" => new(date.AddDays(1), basis, "AFTER", date),
        "ON_OR_AFTER" => new(date, basis, "ON_OR_AFTER", date),
        _ => new(date, basis, "EXACT", null)
    };

    private static bool TryContextualDay(string text, DateOnly reference, DateOnly relative, int day, out DateOnly result)
    {
        result = default;
        var spokenMonth = Months.Where(month => Regex.IsMatch(text, $@"(?i)\b{month.Key}\b", RegexOptions.CultureInvariant))
            .Select(month => month.Value).Distinct().ToArray();
        var candidates = new List<DateOnly>();
        for (var offset = -1; offset <= 1; offset++)
        {
            var month = new DateOnly(relative.Year, relative.Month, 1).AddMonths(offset);
            if (spokenMonth.Length > 0 && !spokenMonth.Contains(month.Month) || day > DateTime.DaysInMonth(month.Year, month.Month)) continue;
            var candidate = new DateOnly(month.Year, month.Month, day);
            if (candidate >= reference) candidates.Add(candidate);
        }
        if (candidates.Count == 0) return false;
        result = candidates.OrderBy(candidate => Math.Abs(candidate.DayNumber - relative.DayNumber)).ThenBy(candidate => candidate).First();
        return true;
    }

    public static bool IsTimeOnlyReference(string text) =>
        !string.IsNullOrWhiteSpace(text) && TimeOnlyReference.IsMatch(text);

    internal static bool MatchesActivityTime(string text, string evidence, string? role, TimeOnly time) =>
        role is "START" or "END" && TryReadExplicitTime(text, evidence, role, out var parsed) && parsed == time;

    private static bool TryGetCaptureLocalDate(Guid clipId, string timeZoneId,
        IReadOnlyList<PrivateNoteClipCaptureTime> captureTimes, DateTimeOffset? systemNowUtc,
        DateOnly? activityDateReference, out DateOnly date, out string referenceBasis)
    {
        date = default;
        referenceBasis = "CAPTURE_TIMESTAMP";
        if (!TryFindTimeZone(timeZoneId, out var timeZone)) return false;
        if (activityDateReference is { } activityDate)
        {
            date = activityDate;
            referenceBasis = "ACTIVITY_DATE";
            return true;
        }
        var capture = captureTimes.SingleOrDefault(item => item.ClipId == clipId);
        var fileModified = capture?.ImportedFileModifiedAtUtc;
        var recordedAt = capture?.RecordedAtUtc;
        var uploadedAt = capture?.UploadedAtUtc;
        var reference = fileModified ?? recordedAt ?? uploadedAt ?? systemNowUtc;
        if (reference is null) return false;
        referenceBasis = fileModified is not null ? "FILE_METADATA"
            : recordedAt is not null ? "CAPTURE_TIMESTAMP" : "SYSTEM_TIMESTAMP";
        date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(reference.Value, timeZone).DateTime);
        return true;
    }

    private static bool TryReadRelativeDayOffset(string text, out int offset)
    {
        var matches = RelativeDay.Matches(text);
        if (matches.Count != 1)
        {
            offset = 0;
            return false;
        }
        var value = matches[0].Groups["day"].Value.ToLowerInvariant();
        if (value is "hoy" or "today") { offset = 0; return true; }
        if (value is "ayer" or "yesterday") { offset = -1; return true; }
        if (value is "anteayer" or "the day before yesterday") { offset = -2; return true; }
        if (value is "ma\u00f1ana" or "tomorrow") { offset = 1; return true; }
        if (value is "pasado ma\u00f1ana" or "day after tomorrow") { offset = 2; return true; }
        offset = 0;
        return false;
    }

    private static bool TryReadRelativeDuration(string text, out int amount, out string unit)
    {
        amount = 0;
        unit = string.Empty;
        var match = SupportedRelativeDuration.Match(text);
        if (!match.Success) return false;
        var amountText = match.Groups["amount"].Value.ToLowerInvariant();
        if (!int.TryParse(amountText, NumberStyles.None, CultureInfo.InvariantCulture, out amount))
        {
            var words = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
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
                ["diez"] = 10,
                ["once"] = 11,
                ["doce"] = 12,
                ["trece"] = 13,
                ["catorce"] = 14,
                ["quince"] = 15,
                ["dieciseis"] = 16,
                ["diecis\u00e9is"] = 16,
                ["diecisiete"] = 17,
                ["dieciocho"] = 18,
                ["diecinueve"] = 19,
                ["veinte"] = 20,
                ["veintiuno"] = 21,
                ["veintidos"] = 22,
                ["veintid\u00f3s"] = 22,
                ["veintitres"] = 23,
                ["veintitr\u00e9s"] = 23,
                ["veinticuatro"] = 24,
                ["veinticinco"] = 25,
                ["veintiseis"] = 26,
                ["veintis\u00e9is"] = 26,
                ["veintisiete"] = 27,
                ["veintiocho"] = 28,
                ["veintinueve"] = 29,
                ["treinta"] = 30
            };
            if (!words.TryGetValue(amountText, out amount)) return false;
        }
        var rawUnit = match.Groups["unit"].Value.ToLowerInvariant();
        unit = rawUnit.StartsWith("min", StringComparison.Ordinal) ? "MINUTE"
            : rawUnit.StartsWith("hor", StringComparison.Ordinal) ? "HOUR"
            : rawUnit.StartsWith("d", StringComparison.Ordinal) ? "DAY"
            : rawUnit.StartsWith("sem", StringComparison.Ordinal) ? "WEEK" : "MONTH";
        if (unit is "MINUTE" or "HOUR") return false;
        return amount is > 0 and <= 3650;
    }

    private static bool TryAddRelativeDuration(DateOnly referenceDate, int amount, string unit, out DateOnly date)
    {
        date = default;
        try
        {
            date = unit switch
            {
                "DAY" when amount <= 3650 => referenceDate.AddDays(amount),
                "WEEK" when amount <= 520 => referenceDate.AddDays(checked(amount * 7)),
                "MONTH" when amount <= 120 => referenceDate.AddMonths(amount),
                _ => default
            };
            return date != default;
        }
        catch (ArgumentOutOfRangeException) { return false; }
        catch (OverflowException) { return false; }
    }

    private static bool TryReadWeekday(string text, out string weekday)
    {
        weekday = string.Empty;
        var match = Weekday.Match(text);
        if (!match.Success) return false;
        weekday = match.Value.ToLowerInvariant() switch
        {
            "lunes" => "MONDAY",
            "martes" => "TUESDAY",
            "mi\u00e9rcoles" or "miercoles" => "WEDNESDAY",
            "jueves" => "THURSDAY",
            "viernes" => "FRIDAY",
            "s\u00e1bado" or "sabado" => "SATURDAY",
            "domingo" => "SUNDAY",
            _ => string.Empty
        };
        return weekday.Length > 0;
    }

    private static bool TryReadExplicitTime(string text, out TimeOnly time)
    {
        if (TryParseTimeExpression(text, out time, out var ambiguous, out _) && !ambiguous) return true;
        time = default;
        return false;
    }

    private static bool TryReadExplicitTime(string text, string evidence, string role, out TimeOnly time)
    {
        if (TryReadExplicitTime(text, out time)) return true;
        var contextual = ExtractActivityTimes(evidence)
            .Where(value => value.Role == role &&
                (value.OriginalText.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                 text.Contains(value.OriginalText, StringComparison.OrdinalIgnoreCase)))
            .Select(value => value.Time).Distinct().ToArray();
        if (contextual.Length == 1)
        {
            time = contextual[0];
            return true;
        }
        time = default;
        return false;
    }

    /// <summary>Extracts only times attached to explicit activity start/end wording. A bare 1–12 hour remains unresolved unless a same-sentence start period safely disambiguates the end.</summary>
    public static IReadOnlyList<AiProposalActivityTimeSuggestion> ExtractActivityTimes(string evidence)
    {
        if (string.IsNullOrWhiteSpace(evidence)) return [];
        var startCue = ActivityStartCue.Match(evidence);
        var endCue = ActivityEndCue.Match(evidence, startCue.Success ? startCue.Index + startCue.Length : 0);
        var suggestions = new List<AiProposalActivityTimeSuggestion>(2);
        TimeMention? startMention = null;

        if (startCue.Success)
        {
            var segmentEnd = endCue.Success ? endCue.Index : FindSentenceEnd(evidence, startCue.Index + startCue.Length);
            var mentions = FindTimeMentions(evidence, startCue.Index + startCue.Length, segmentEnd);
            if (mentions.Count == 1 && TryParseTimeExpression(mentions[0].Text, out var time, out var ambiguous, out var period))
            {
                startMention = new TimeMention(mentions[0].Text, time, ambiguous, period);
                if (!ambiguous)
                    suggestions.Add(new(mentions[0].Text,
                        EvidenceExcerpt(evidence, startCue.Index, mentions[0].Index + mentions[0].Text.Length),
                        "START", time, "EXPLICIT_TIME"));
            }
        }

        if (endCue.Success)
        {
            var segmentEnd = FindSentenceEnd(evidence, endCue.Index + endCue.Length);
            var mentions = FindTimeMentions(evidence, endCue.Index + endCue.Length, segmentEnd);
            if (mentions.Count == 1 && TryParseTimeExpression(mentions[0].Text, out var time, out var ambiguous, out var period))
            {
                var basis = "EXPLICIT_TIME";
                if (ambiguous && startMention is { IsAmbiguous: false, Period: not null } start &&
                    TryApplyPeriod(mentions[0].Text, start.Period, out var contextualTime) &&
                    contextualTime > start.Time && contextualTime - start.Time <= TimeSpan.FromHours(6))
                {
                    time = contextualTime;
                    ambiguous = false;
                    basis = "SAME_ACTIVITY_PERIOD_INFERRED";
                }
                if (!ambiguous)
                {
                    var contextStart = startCue.Success ? startCue.Index : endCue.Index;
                    suggestions.Add(new(mentions[0].Text,
                        EvidenceExcerpt(evidence, contextStart, mentions[0].Index + mentions[0].Text.Length),
                        "END", time, basis));
                }
            }
        }

        return suggestions;
    }

    private static int FindSentenceEnd(string text, int start)
    {
        var end = text.IndexOfAny(['.', ';', '?', '!'], start);
        return end < 0 ? text.Length : end;
    }

    private static string EvidenceExcerpt(string source, int contextStart, int contextEnd)
    {
        var start = source.LastIndexOfAny(['.', ';', '?', '!'], Math.Max(0, contextStart - 1));
        start = start < 0 ? 0 : start + 1;
        var end = FindSentenceEnd(source, contextEnd);
        var length = Math.Max(0, end - start);
        if (length > 1_000)
        {
            start = Math.Max(start, contextStart - 250);
            end = Math.Min(source.Length, start + 1_000);
        }
        return source[start..end].Trim();
    }

    private static List<(string Text, int Index)> FindTimeMentions(string evidence, int start, int end)
    {
        var segment = evidence[start..Math.Max(start, end)];
        var numeric = NumericTime.Matches(segment).Cast<Match>().ToArray();
        var mentions = SpokenTime.Matches(segment).Cast<Match>()
            .Where(match => !numeric.Any(clock => match.Index < clock.Index + clock.Length && clock.Index < match.Index + match.Length))
            .Concat(numeric)
            .OrderBy(match => match.Index)
            .Select(match => (match.Value, start + match.Index)).ToList();
        return mentions;
    }

    private static bool TryParseTimeExpression(string text, out TimeOnly time, out bool ambiguous, out string? period)
    {
        var numeric = NumericTime.Match(text);
        if (numeric.Success && int.TryParse(numeric.Groups["hour"].Value, out var numericHour) &&
            int.TryParse(numeric.Groups["minute"].Value, out var numericMinute) && numericHour <= 23)
        {
            time = new TimeOnly(numericHour, numericMinute);
            ambiguous = false;
            period = null;
            return true;
        }

        var spoken = SpokenTime.Match(text);
        if (!spoken.Success || !TryReadHour(spoken.Groups["hour"].Value, out var hour))
        {
            time = default;
            ambiguous = false;
            period = null;
            return false;
        }
        var minute = spoken.Groups["fraction"].Value.ToLowerInvariant() switch { "media" => 30, "cuarto" => 15, _ => 0 };
        period = spoken.Groups["period"].Value.ToLowerInvariant();
        if (period.Length > 0)
        {
            time = new TimeOnly(ApplyPeriod(hour, period), minute);
            ambiguous = false;
            return true;
        }
        time = new TimeOnly(hour % 24, minute);
        ambiguous = hour is >= 1 and <= 12;
        if (hour > 12) period = "24H";
        return true;
    }

    private static bool TryReadHour(string value, out int hour)
    {
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out hour)) return hour is >= 0 and <= 23;
        hour = value.ToLowerInvariant() switch
        {
            "un" or "uno" or "una" => 1,
            "dos" => 2,
            "tres" => 3,
            "cuatro" => 4,
            "cinco" => 5,
            "seis" => 6,
            "siete" => 7,
            "ocho" => 8,
            "nueve" => 9,
            "diez" => 10,
            "once" => 11,
            "doce" => 12,
            _ => -1
        };
        return hour > 0;
    }

    private static bool TryApplyPeriod(string text, string period, out TimeOnly time)
    {
        var spoken = SpokenTime.Match(text);
        if (!spoken.Success || spoken.Groups["period"].Length > 0 || !TryReadHour(spoken.Groups["hour"].Value, out var hour))
        {
            time = default;
            return false;
        }
        var minute = spoken.Groups["fraction"].Value.ToLowerInvariant() switch { "media" => 30, "cuarto" => 15, _ => 0 };
        time = new TimeOnly(ApplyPeriod(hour, period), minute);
        return true;
    }

    private static int ApplyPeriod(int hour, string period) => period switch
    {
        "tarde" when hour < 12 => hour + 12,
        "noche" when hour == 12 => 0,
        "noche" when hour >= 7 => hour + 12,
        "madrugada" when hour == 12 => 0,
        _ => hour == 24 ? 0 : hour
    };

    private sealed record TimeMention(string Text, TimeOnly Time, bool IsAmbiguous, string? Period);

    private static string EvidencePrefixBeforeDate(string evidence, DateOnly date)
    {
        foreach (Match match in FullYearDateInEvidence.Matches(evidence))
        {
            if (!TryParseFullYearDate(match.Value, out var found) || found != date) continue;
            return evidence[..match.Index];
        }
        foreach (Match match in YearlessWrittenDate.Matches(evidence))
        {
            var month = Months[match.Groups["month"].Value];
            if (!int.TryParse(match.Groups["day"].Value, out var day) || day != date.Day || month != date.Month) continue;
            return evidence[..match.Index];
        }
        return evidence;
    }

    private static bool TryParseDate(string text, string evidence, out DateOnly date, out string? basis)
    {
        date = default;
        basis = null;
        var fullDates = FullYearDateInEvidence.Matches(text);
        if (fullDates.Count == 1 && TryParseFullYearDate(fullDates[0].Value, out date))
        {
            basis = "EXPLICIT_ABSOLUTE";
            return true;
        }

        var yearlessDates = YearlessWrittenDate.Matches(text);
        if (yearlessDates.Count != 1 || !TryResolveYearFromEvidence(yearlessDates[0], evidence, out date)) return false;
        basis = "SAME_SENTENCE_YEAR_INHERITED";
        return true;
    }

    private static bool TryResolveYearFromEvidence(Match yearless, string evidence, out DateOnly date)
    {
        date = default;
        var anchors = FullYearDateInEvidence.Matches(evidence);
        var parsedAnchors = anchors.Select(match => TryParseFullYearDate(match.Value, out var parsed) ? parsed : (DateOnly?)null)
            .Where(value => value.HasValue).Select(value => value!.Value).ToArray();
        if (parsedAnchors.Length == 0 || parsedAnchors.Select(value => value.Year).Distinct().Count() != 1) return false;
        var month = Months[yearless.Groups["month"].Value];
        if (!int.TryParse(yearless.Groups["day"].Value, out var day)) return false;
        var earliestAnchor = parsedAnchors.Min();
        if (!DateOnly.TryParseExact($"{day}/{month}/{earliestAnchor.Year}", "d/M/yyyy", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out date) || date < earliestAnchor || date.DayNumber - earliestAnchor.DayNumber > 90)
            return false;
        return true;
    }

    private static bool WeekdayMatches(string text, DateOnly date)
    {
        var match = Weekday.Match(text);
        return !match.Success || Weekdays[match.Value] == date.DayOfWeek;
    }

    private static bool TryParseFullYearDate(string value, out DateOnly date)
    {
        var iso = IsoDate.Match(value);
        if (iso.Success)
            return DateOnly.TryParseExact(iso.Groups["date"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out date);
        var written = WrittenDate.Match(value);
        if (written.Success)
            return DateOnly.TryParseExact($"{written.Groups["day"].Value}/{Months[written.Groups["month"].Value]}/{written.Groups["year"].Value}",
                "d/M/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
        date = default;
        return false;
    }

    private static AiProposalTemporalResolution Unresolved() => new(null, null, "UNRESOLVED", null);

    public static bool TryFindTimeZone(string? timeZoneId, out TimeZoneInfo timeZone)
    {
        timeZone = TimeZoneInfo.Utc;
        if (string.IsNullOrWhiteSpace(timeZoneId) || timeZoneId.Length > 100 || timeZoneId.Contains(' ')) return false;
        try { timeZone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId); return true; }
        catch (TimeZoneNotFoundException) { return false; }
        catch (InvalidTimeZoneException) { return false; }
    }
}
