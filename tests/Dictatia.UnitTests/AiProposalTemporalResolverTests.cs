using Dictatia.Api.AIProcessing.Application;
using Dictatia.Api.Recordings.Application;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class AiProposalTemporalResolverTests
{
    private static readonly Guid ClipId = Guid.Parse("e1a4aeda-c95a-4508-b3a4-2af08895dfb6");

    [Theory]
    [InlineData("2026-11-05", "2026-11-05")]
    [InlineData("5 de noviembre de 2026", "2026-11-05")]
    [InlineData("5 de setiembre de 2026", "2026-09-05")]
    public void Parses_supported_unambiguous_absolute_dates(string text, string expected)
    {
        var result = Resolve(text, text, "EXPLICIT", "Europe/Madrid", []);

        Assert.Equal(DateOnly.Parse(expected), result.Date);
        Assert.Equal("EXPLICIT_ABSOLUTE", result.Basis);
    }

    [Theory]
    [InlineData("5 de noviembre", "EXPLICIT")]
    [InlineData("11/05/2026", "EXPLICIT")]
    [InlineData("el próximo viernes", "EXPLICIT")]
    [InlineData("2026-02-30", "EXPLICIT")]
    [InlineData("2026-11-05", "UNCERTAIN")]
    public void Leaves_ambiguous_invalid_or_uncertain_expressions_unresolved(string text, string certainty)
    {
        var result = Resolve(text, text, certainty, "Europe/Madrid", []);

        Assert.Null(result.Date);
        Assert.Null(result.Basis);
    }

    [Fact]
    public void Inherits_a_year_from_the_same_sentence_when_all_explicit_anchors_agree()
    {
        var evidence = "El 5 de noviembre de 2026 visité al cliente y acordamos enviarle una oferta el 9 de noviembre.";
        var result = Resolve("9 de noviembre", evidence, "EXPLICIT", "Europe/Madrid", []);

        Assert.Equal(new DateOnly(2026, 11, 9), result.Date);
        Assert.Equal("SAME_SENTENCE_YEAR_INHERITED", result.Basis);
    }

    [Theory]
    [InlineData("El 5 de noviembre de 2026 y el 9 de noviembre.", "4 de noviembre")]
    [InlineData("Se acordó el 9 de noviembre.", "9 de noviembre")]
    [InlineData("El 5 de noviembre de 2026 y el 9 de noviembre de 2027.", "10 de noviembre")]
    public void Does_not_inherit_a_year_when_its_value_or_order_is_ambiguous(string evidence, string text)
    {
        var result = Resolve(text, evidence, "EXPLICIT", "Europe/Madrid", []);

        Assert.Null(result.Date);
        Assert.Null(result.Basis);
    }

    [Fact]
    public void Inherits_a_year_when_multiple_temporal_anchors_agree_on_the_same_year()
    {
        var evidence = "El 5 de noviembre de 2026 visitamos al cliente, enviamos la oferta antes del 12 de noviembre de 2026 y consultaremos logística el 16 de noviembre antes de responder el 20 de noviembre de 2026.";
        var result = Resolve("16 de noviembre", evidence, "EXPLICIT", "Europe/Madrid", []);

        Assert.Equal(new DateOnly(2026, 11, 16), result.Date);
        Assert.Equal("SAME_SENTENCE_YEAR_INHERITED", result.Basis);
    }

    [Fact]
    public void Inherits_a_unique_year_anchor_for_a_nearby_later_month_without_turning_a_period_into_a_day()
    {
        var evidence = "El 5 de noviembre de 2026 visitamos al cliente, revisaremos la propuesta el 9 de diciembre y la primera semana de diciembre volveremos a hablar.";
        var inherited = Resolve("9 de diciembre", evidence, "EXPLICIT", "Europe/Madrid", []);
        var period = Resolve("primera semana de diciembre", evidence, "EXPLICIT", "Europe/Madrid", []);

        Assert.Equal(new DateOnly(2026, 12, 9), inherited.Date);
        Assert.Equal("SAME_SENTENCE_YEAR_INHERITED", inherited.Basis);
        Assert.Equal("APPROXIMATE_PERIOD", period.Interpretation);
        Assert.Null(period.Date);
    }

    [Fact]
    public void Resolves_exclusive_deadlines_to_the_last_safe_crm_date_and_keeps_the_boundary()
    {
        var evidence = "Enviar la oferta antes del 12 de noviembre de 2026.";
        var result = Resolve("12 de noviembre de 2026", evidence, "EXPLICIT", "Europe/Madrid", []);

        Assert.Equal("BEFORE", result.Interpretation);
        Assert.Equal(new DateOnly(2026, 11, 11), result.Date);
        Assert.Equal(new DateOnly(2026, 11, 12), result.BoundaryDate);
    }

    [Fact]
    public void Resolves_deadline_boundary_from_a_longer_evidence_excerpt_with_other_dates()
    {
        var evidence = "El 5 de noviembre de 2026 visité al cliente. Enviaremos la oferta antes del 12 de noviembre de 2026; consultaremos logística el 16 de noviembre; confirmaremos la respuesta antes del 20 de noviembre de 2026.";
        var result = Resolve("antes del 12 de noviembre de 2026", evidence, "EXPLICIT", "Europe/Madrid", []);

        Assert.Equal("BEFORE", result.Interpretation);
        Assert.Equal(new DateOnly(2026, 11, 11), result.Date);
        Assert.Equal(new DateOnly(2026, 11, 12), result.BoundaryDate);
    }

    [Fact]
    public void Leaves_weekday_mismatch_and_next_friday_wording_unresolved()
    {
        var mismatch = Resolve("lunes 6 de noviembre de 2026", "lunes 6 de noviembre de 2026", "EXPLICIT", "Europe/Madrid", []);
        var ambiguous = Resolve("el viernes que viene", "el viernes que viene", "EXPLICIT", "Europe/Madrid", []);

        Assert.Null(mismatch.Date);
        Assert.Null(ambiguous.Date);
    }

    [Theory]
    [InlineData("hoy", 0)]
    [InlineData("ayer", -1)]
    [InlineData("mañana", 1)]
    [InlineData("pasado mañana", 2)]
    public void Resolves_relative_dates_from_the_exact_clip_capture_in_the_requested_zone(string text, int offset)
    {
        var capture = new DateTimeOffset(2026, 11, 5, 23, 30, 0, TimeSpan.Zero);
        var result = Resolve(text, text, "EXPLICIT", "Europe/Madrid", [new PrivateNoteClipCaptureTime(ClipId, capture)]);

        Assert.Equal(new DateOnly(2026, 11, 6).AddDays(offset), result.Date);
        Assert.Equal("CAPTURE_TIMESTAMP_RELATIVE", result.Basis);
    }

    [Fact]
    public void Relative_date_remains_unresolved_without_matching_clip_reference_or_exact_evidence()
    {
        var otherClip = Guid.NewGuid();
        var capture = new PrivateNoteClipCaptureTime(otherClip, new DateTimeOffset(2026, 11, 5, 10, 0, 0, TimeSpan.Zero));

        Assert.Null(Resolve("mañana", "mañana", "EXPLICIT", "Europe/Madrid", [capture]).Date);
        Assert.Null(Resolve("mañana", "captured text without the date phrase", "EXPLICIT", "Europe/Madrid", [capture]).Date);
    }

    [Fact]
    public void Converts_capture_to_local_calendar_date_before_adding_a_day_across_dst_boundary()
    {
        var beforeSpringChange = new PrivateNoteClipCaptureTime(ClipId, new DateTimeOffset(2026, 3, 28, 23, 30, 0, TimeSpan.Zero));
        var result = Resolve("mañana", "mañana", "EXPLICIT", "Europe/Madrid", [beforeSpringChange]);

        Assert.Equal(new DateOnly(2026, 3, 30), result.Date);
    }

    [Fact]
    public void Resolves_a_structured_relative_day_from_the_clip_capture_in_the_note_timezone()
    {
        var capture = new PrivateNoteClipCaptureTime(ClipId, new DateTimeOffset(2026, 11, 5, 23, 30, 0, TimeSpan.Zero));
        var result = ResolveSemantic("mañana", "Mañana enviaremos la oferta.",
            Temporal("RELATIVE_DAY", "COMMITMENT", relativeOffsetDays: 1, relatedItemIndex: 0),
            "Europe/Madrid", [capture]);

        Assert.Equal(new DateOnly(2026, 11, 7), result.Date);
        Assert.Equal("CAPTURE_TIMESTAMP_RELATIVE", result.Basis);
    }

    [Fact]
    public void Resolves_relative_durations_and_checks_a_corrobating_day_of_month()
    {
        var capture = new PrivateNoteClipCaptureTime(ClipId, new DateTimeOffset(2026, 11, 6, 10, 0, 0, TimeSpan.Zero));
        var result = ResolveSemantic("dentro de diez días", "A más tardar dentro de diez días.",
            Temporal("RELATIVE_DURATION", "COMMITMENT", "ON_OR_BEFORE", relativeAmount: 10,
                relativeUnit: "DAY", corroboratingDayOfMonth: 16, relatedItemIndex: 0), "Europe/Madrid", [capture]);
        Assert.Equal(new DateOnly(2026, 11, 16), result.Date);
        Assert.Equal(new DateOnly(2026, 11, 16), result.BoundaryDate);
        Assert.Equal("ON_OR_BEFORE", result.Interpretation);

        var conflict = ResolveSemantic("dentro de diez días", "A más tardar dentro de diez días.",
            Temporal("RELATIVE_DURATION", "COMMITMENT", "ON_OR_BEFORE", relativeAmount: 10,
                relativeUnit: "DAY", corroboratingDayOfMonth: 17, relatedItemIndex: 0), "Europe/Madrid", [capture]);
        Assert.Null(conflict.Date);
    }

    [Fact]
    public void Leaves_weekday_next_ambiguous_but_resolves_a_future_this_week_day()
    {
        var capture = new PrivateNoteClipCaptureTime(ClipId, new DateTimeOffset(2026, 11, 2, 10, 0, 0, TimeSpan.Zero));
        var thisFriday = ResolveSemantic("este viernes", "La visita será este viernes.",
            Temporal("WEEKDAY", "ACTIVITY", weekday: "FRIDAY", weekdayQualifier: "THIS", relatedItemIndex: 0), "Europe/Madrid", [capture]);
        Assert.Equal(new DateOnly(2026, 11, 6), thisFriday.Date);

        var nextTuesday = ResolveSemantic("el próximo martes", "La visita será el próximo martes.",
            Temporal("WEEKDAY", "ACTIVITY", weekday: "TUESDAY", weekdayQualifier: "NEXT", relatedItemIndex: 0), "Europe/Madrid", [capture]);
        Assert.Null(nextTuesday.Date);
    }

    [Fact]
    public void Resolves_a_stated_activity_time_only_when_spoken_evidence_matches()
    {
        var result = ResolveSemantic("a las cuatro de la tarde", "La visita empieza a las cuatro de la tarde.",
            Temporal("TIME_OF_DAY", "ACTIVITY", timeRole: "START", localTime: "16:00:00", relatedItemIndex: 0),
            "Europe/Madrid", []);
        Assert.Equal(new TimeOnly(16, 0), result.Time);

        var mismatch = ResolveSemantic("a las cuatro de la tarde", "La visita empieza a las cuatro de la tarde.",
            Temporal("TIME_OF_DAY", "ACTIVITY", timeRole: "START", localTime: "04:00:00", relatedItemIndex: 0),
            "Europe/Madrid", []);
        Assert.Null(mismatch.Time);
    }

    [Fact]
    public void Does_not_trust_a_normalized_date_that_conflicts_with_its_source_evidence()
    {
        var result = ResolveSemantic("5 de noviembre de 2026", "Visité al cliente el 5 de noviembre de 2026.",
            Temporal("ABSOLUTE_DATE", "ACTIVITY", localDate: "2026-11-06", relatedItemIndex: 0), "Europe/Madrid", []);

        Assert.Null(result.Date);
    }

    private static AiProposalTemporalResolution ResolveSemantic(string text, string evidence,
        AiTemporalInterpretation temporal, string timeZoneId, IReadOnlyList<PrivateNoteClipCaptureTime> captureTimes) =>
        AiProposalTemporalResolver.Resolve(text, evidence, "EXPLICIT", ClipId, temporal, timeZoneId, captureTimes);

    private static AiTemporalInterpretation Temporal(string kind, string target, string constraint = "EXACT",
        string? localDate = null, int? relativeOffsetDays = null, int? relativeAmount = null,
        string? relativeUnit = null, string? weekday = null, string? weekdayQualifier = null,
        string? localTime = null, string timeRole = "NOT_APPLICABLE", int? relatedItemIndex = 0,
        int? corroboratingDayOfMonth = null) => new(kind, target, constraint, localDate, null, relativeOffsetDays,
        relativeAmount, relativeUnit, weekday, weekdayQualifier, localTime, timeRole, relatedItemIndex, corroboratingDayOfMonth);

    private static AiProposalTemporalResolution Resolve(string text, string evidence, string certainty,
        string timeZoneId, IReadOnlyList<PrivateNoteClipCaptureTime> captureTimes) =>
        AiProposalTemporalResolver.Resolve(text, evidence, certainty, ClipId, timeZoneId, captureTimes);
}
