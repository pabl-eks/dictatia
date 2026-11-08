using System.Globalization;
using System.Text.RegularExpressions;
using Dictatia.Api.Recordings.Application;

namespace Dictatia.Api.AIProcessing.Application;

public sealed record AiProposalTemporalResolution(DateOnly? Date, string? Basis, string Interpretation, DateOnly? BoundaryDate, TimeOnly? Time = null);

/// <summary>Parses the small, conservative temporal grammar used by private proposal projection.</summary>
public static class AiProposalTemporalResolver
{
    private static readonly Regex IsoDate = new(@"(?<!\d)(?<date>\d{4}-\d{2}-\d{2})(?!\d)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex WrittenDate = new(@"(?i)(?<day>\d{1,2})\s+de\s+(?<month>enero|febrero|marzo|abril|mayo|junio|julio|agosto|septiembre|setiembre|octubre|noviembre|diciembre)\s+de\s+(?<year>\d{4})", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex YearlessWrittenDate = new(@"(?i)(?<!\d)(?<day>\d{1,2})\s+de\s+(?<month>enero|febrero|marzo|abril|mayo|junio|julio|agosto|septiembre|setiembre|octubre|noviembre|diciembre)(?!\s+de\s+\d{4})", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex FullYearDateInEvidence = new(@"(?i)(?<!\d)(?:\d{4}-\d{2}-\d{2}|\d{1,2}\s+de\s+(?:enero|febrero|marzo|abril|mayo|junio|julio|agosto|septiembre|setiembre|octubre|noviembre|diciembre)\s+de\s+\d{4})(?!\d)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SupportedRelativeDuration = new(@"(?i)\b(?<bound>dentro\s+de|en|within|in)\s+(?<amount>\d+|una?|uno|dos|tres|cuatro|cinco|seis|siete|ocho|nueve|diez|once|doce|trece|catorce|quince|diecis(?:e|\u00e9)is|diecisiete|dieciocho|diecinueve|veinte|veintiuno|veintid(?:o|\u00f3)s|veintitr(?:e|\u00e9)s|veinticuatro|veinticinco|veintis(?:e|\u00e9)is|veintisiete|veintiocho|veintinueve|treinta)\s+(?<unit>minutos?|horas?|d[i\u00ed]as?|semanas?|mes(?:es)?)\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex NumericTime = new(@"(?<!\d)(?<hour>\d{1,2}):(?<minute>[0-5]\d)(?!\d)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SpokenTime = new(@"(?i)\b(?:a\s+las?|sobre\s+las?)\s+(?<hour>una?|un|dos|tres|cuatro|cinco|seis|siete|ocho|nueve|diez|once|doce)(?:\s+y\s+(?<fraction>media|cuarto))?(?:\s+de\s+la\s+(?<period>ma\u00f1ana|tarde|noche))?\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ApproximatePeriod = new(@"(?i)\bprimera\s+semana\s+de\s+(enero|febrero|marzo|abril|mayo|junio|julio|agosto|septiembre|setiembre|octubre|noviembre|diciembre)\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex BeforeBoundary = new(@"(?i)\bantes\s+(?:del|de)\s+(?:d[ií]a\s+)?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex InclusiveBoundary = new(@"(?i)\b(?:hasta\s+(?:el\s+)?|como\s+m[aá]ximo\s+(?:el\s+)?|a\s+m[aá]s\s+tardar\s+(?:el\s+)?)(?:d[ií]a\s+)?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Weekday = new(@"(?i)\b(lunes|martes|mi[eé]rcoles|jueves|viernes|s[aá]bado|domingo)\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);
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

    public static AiProposalTemporalResolution Resolve(
        string text,
        string evidence,
        string certainty,
        Guid clipId,
        string timeZoneId,
        IReadOnlyList<PrivateNoteClipCaptureTime> captureTimes)
    {
        if (certainty != "EXPLICIT" || string.IsNullOrWhiteSpace(text) ||
            !evidence.Contains(text, StringComparison.OrdinalIgnoreCase)) return Unresolved();

        var value = text.Trim();
        if (ApproximatePeriod.IsMatch(value))
            return new(null, null, "APPROXIMATE_PERIOD", null);

        if (TryParseDate(value, evidence, out var parsed, out var basis) && WeekdayMatches(value, parsed))
        {
            var prefix = EvidencePrefixBeforeDate(evidence, parsed);
            if (BeforeBoundary.IsMatch(prefix))
                return parsed == DateOnly.MinValue ? Unresolved() : new(parsed.AddDays(-1), basis, "BEFORE", parsed);
            if (InclusiveBoundary.IsMatch(prefix))
                return new(parsed, basis, "ON_OR_BEFORE", parsed);
            if (AfterBoundary.IsMatch(prefix))
                return parsed == DateOnly.MaxValue ? Unresolved() : new(parsed.AddDays(1), basis, "AFTER", parsed);
            if (InclusiveAfterBoundary.IsMatch(prefix))
                return new(parsed, basis, "ON_OR_AFTER", parsed);
            return new(parsed, basis, "EXACT", null);
        }

        var offset = value.ToLowerInvariant() switch
        {
            "hoy" or "el día de hoy" => 0,
            "ayer" => -1,
            "mañana" => 1,
            "pasado mañana" => 2,
            _ => int.MinValue
        };
        if (offset == int.MinValue || !TryFindTimeZone(timeZoneId, out var timeZone)) return Unresolved();
        var captured = captureTimes.SingleOrDefault(item => item.ClipId == clipId)?.RecordedAtUtc;
        if (captured is null) return Unresolved();
        var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(captured.Value, timeZone).DateTime);
        return new(localDate.AddDays(offset), "CAPTURE_TIMESTAMP_RELATIVE", "EXACT", null);
    }

    public static AiProposalTemporalResolution Resolve(
        string text,
        string evidence,
        string certainty,
        Guid clipId,
        AiTemporalInterpretation temporal,
        string timeZoneId,
        IReadOnlyList<PrivateNoteClipCaptureTime> captureTimes)
    {
        if (certainty == "UNCERTAIN" || string.IsNullOrWhiteSpace(text) ||
            !evidence.Contains(text, StringComparison.OrdinalIgnoreCase)) return Unresolved();

        if (temporal.Kind == "TIME_OF_DAY")
        {
            if (temporal.TimeRole is not ("START" or "END") ||
                !TimeOnly.TryParseExact(temporal.LocalTime, ["HH:mm", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var proposedTime) ||
                !TryReadExplicitTime(text, out var spokenTime) || spokenTime != proposedTime) return Unresolved();
            return new(null, "EXPLICIT_TIME", "TIME_OF_DAY", null, proposedTime);
        }
        if (temporal.Kind == "APPROXIMATE_PERIOD") return new(null, null, "APPROXIMATE_PERIOD", null);
        if (temporal.Kind == "DATE_RANGE")
            return new(null, null, "DATE_RANGE", null);
        if (temporal.Kind == "ABSOLUTE_DATE")
        {
            var parsed = Resolve(text, evidence, certainty, clipId, timeZoneId, captureTimes);
            if (parsed.Date is null) return parsed;
            var sourceDate = parsed.BoundaryDate ?? parsed.Date;
            if (temporal.LocalDate is not null &&
                (!DateOnly.TryParseExact(temporal.LocalDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var normalized) || normalized != sourceDate))
                return Unresolved();
            if (temporal.Constraint is not ("NOT_APPLICABLE" or "EXACT") && temporal.Constraint != parsed.Interpretation)
                return Unresolved();
            if (temporal.Constraint == "EXACT" && parsed.Interpretation != "EXACT") return Unresolved();
            return parsed;
        }
        if (temporal.Kind == "RELATIVE_DAY")
        {
            if (!TryReadRelativeDayOffset(text, out var spokenOffset) || temporal.RelativeOffsetDays != spokenOffset ||
                !TryGetCaptureLocalDate(clipId, timeZoneId, captureTimes, out var referenceDate)) return Unresolved();
            return ApplyRelative(referenceDate, spokenOffset, temporal, null);
        }
        if (temporal.Kind == "RELATIVE_DURATION")
        {
            if (!TryReadRelativeDuration(text, out var amount, out var unit, out var bound) ||
                temporal.RelativeAmount != amount || temporal.RelativeUnit != unit ||
                !TryGetCaptureLocalDate(clipId, timeZoneId, captureTimes, out var referenceDate)) return Unresolved();
            if ((bound == "BOUND" && temporal.Constraint is not ("BEFORE" or "ON_OR_BEFORE")) ||
                (bound == "EXACT" && temporal.Constraint is not ("EXACT" or "ON_OR_AFTER")) ||
                !TryAddRelativeDuration(referenceDate, amount, unit, out var resolved)) return Unresolved();
            if (temporal.CorroboratingDayOfMonth is { } day && resolved.Day != day) return Unresolved();
            return ApplyRelative(resolved, 0, temporal, "CAPTURE_TIMESTAMP_RELATIVE_DURATION");
        }
        if (temporal.Kind == "WEEKDAY")
        {
            if (!TryReadWeekday(text, out var spokenWeekday) || temporal.Weekday != spokenWeekday ||
                !TryGetCaptureLocalDate(clipId, timeZoneId, captureTimes, out var referenceDate) ||
                !Enum.TryParse<DayOfWeek>(spokenWeekday, ignoreCase: true, out var dayOfWeek)) return Unresolved();
            var delta = ((int)dayOfWeek - (int)referenceDate.DayOfWeek + 7) % 7;
            if (temporal.WeekdayQualifier == "NEXT") return Unresolved();
            if (temporal.WeekdayQualifier == "PREVIOUS")
            {
                if (!Regex.IsMatch(text, @"(?i)\b(?:pasado|anterior|last|previous)\b", RegexOptions.CultureInvariant)) return Unresolved();
                return new(referenceDate.AddDays(delta == 0 ? -7 : delta - 7), "CAPTURE_TIMESTAMP_WEEKDAY", "EXACT", null);
            }
            if (delta == 0 || temporal.WeekdayQualifier == "THIS" && delta > 6 - ((int)referenceDate.DayOfWeek + 6) % 7)
                return Unresolved();
            return new(referenceDate.AddDays(delta), "CAPTURE_TIMESTAMP_WEEKDAY", "EXACT", null);
        }
        return Unresolved();
    }

    private static AiProposalTemporalResolution ApplyRelative(DateOnly date, int offset, AiTemporalInterpretation temporal, string? basis)
    {
        var resolved = offset == 0 ? date : date.AddDays(offset);
        if (temporal.CorroboratingDayOfMonth is { } day && resolved.Day != day) return Unresolved();
        var resolutionBasis = basis ?? "CAPTURE_TIMESTAMP_RELATIVE";
        return temporal.Constraint switch
        {
            "BEFORE" => new(resolved.AddDays(-1), resolutionBasis, "BEFORE", resolved),
            "ON_OR_BEFORE" => new(resolved, resolutionBasis, "ON_OR_BEFORE", resolved),
            "AFTER" => new(resolved, resolutionBasis, "AFTER", resolved),
            "ON_OR_AFTER" => new(resolved, resolutionBasis, "ON_OR_AFTER", resolved),
            _ => new(resolved, resolutionBasis, "EXACT", null)
        };
    }

    private static bool TryGetCaptureLocalDate(Guid clipId, string timeZoneId,
        IReadOnlyList<PrivateNoteClipCaptureTime> captureTimes, out DateOnly date)
    {
        date = default;
        if (!TryFindTimeZone(timeZoneId, out var timeZone)) return false;
        var captured = captureTimes.SingleOrDefault(item => item.ClipId == clipId)?.RecordedAtUtc;
        if (captured is null) return false;
        date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(captured.Value, timeZone).DateTime);
        return true;
    }

    private static bool TryReadRelativeDayOffset(string text, out int offset)
    {
        var value = text.Trim().ToLowerInvariant();
        if (value is "hoy" or "today" or "el d\u00eda de hoy") { offset = 0; return true; }
        if (value is "ayer" or "yesterday") { offset = -1; return true; }
        if (value is "anteayer" or "the day before yesterday") { offset = -2; return true; }
        if (value is "ma\u00f1ana" or "tomorrow") { offset = 1; return true; }
        if (value is "pasado ma\u00f1ana" or "day after tomorrow") { offset = 2; return true; }
        offset = 0;
        return false;
    }

    private static bool TryReadRelativeDuration(string text, out int amount, out string unit, out string bound)
    {
        amount = 0;
        unit = string.Empty;
        bound = string.Empty;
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
        var cue = match.Groups["bound"].Value.ToLowerInvariant();
        bound = cue is "dentro de" or "within" ? "BOUND" : "EXACT";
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
        var numeric = NumericTime.Match(text);
        if (numeric.Success && int.TryParse(numeric.Groups["hour"].Value, out var hour) &&
            int.TryParse(numeric.Groups["minute"].Value, out var minute) && hour <= 23)
        {
            time = new TimeOnly(hour, minute);
            return true;
        }
        var spoken = SpokenTime.Match(text);
        var hours = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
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
            ["doce"] = 12
        };
        if (spoken.Success && hours.TryGetValue(spoken.Groups["hour"].Value, out hour))
        {
            var period = spoken.Groups["period"].Value.ToLowerInvariant();
            if (period is "tarde" or "noche" && hour < 12) hour += 12;
            else if (period.Length == 0) { time = default; return false; }
            var minutes = spoken.Groups["fraction"].Value.ToLowerInvariant() switch { "media" => 30, "cuarto" => 15, _ => 0 };
            time = new TimeOnly(hour == 24 ? 0 : hour, minutes);
            return true;
        }
        time = default;
        return false;
    }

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
