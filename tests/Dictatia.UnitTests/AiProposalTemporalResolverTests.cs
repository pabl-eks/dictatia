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
    public void Inherits_a_unique_year_anchor_for_a_nearby_later_month_and_proposes_the_approved_operational_day_for_a_period()
    {
        var evidence = "El 5 de noviembre de 2026 visitamos al cliente, revisaremos la propuesta el 9 de diciembre y la primera semana de diciembre volveremos a hablar.";
        var inherited = Resolve("9 de diciembre", evidence, "EXPLICIT", "Europe/Madrid", []);
        var period = Resolve("primera semana de diciembre", evidence, "EXPLICIT", "Europe/Madrid", []);

        Assert.Equal(new DateOnly(2026, 12, 9), inherited.Date);
        Assert.Equal("SAME_SENTENCE_YEAR_INHERITED", inherited.Basis);
        Assert.Equal("APPROXIMATE_PERIOD", period.Interpretation);
        Assert.Equal(new DateOnly(2026, 12, 4), period.Date);
        Assert.Equal("APPROXIMATE", period.DateKind);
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
    public void Keeps_a_spoken_date_with_a_weekday_conflict_and_requires_a_reference_for_relative_wording()
    {
        var mismatch = Resolve("lunes 6 de noviembre de 2026", "lunes 6 de noviembre de 2026", "EXPLICIT", "Europe/Madrid", []);
        var ambiguous = Resolve("el viernes que viene", "el viernes que viene", "EXPLICIT", "Europe/Madrid", []);

        Assert.Equal(new DateOnly(2026, 11, 6), mismatch.Date);
        Assert.Equal("LOW", mismatch.Confidence);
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
    public void Imported_file_timestamp_is_the_priority_reference_for_relative_language()
    {
        var recordedAt = new DateTimeOffset(2026, 11, 4, 23, 30, 0, TimeSpan.Zero);
        var fileMetadata = new PrivateNoteClipCaptureTime(ClipId, recordedAt,
            new DateTimeOffset(2026, 11, 5, 23, 30, 0, TimeSpan.Zero));

        var legacy = Resolve("ma\u00f1ana", "ma\u00f1ana", "EXPLICIT", "Europe/Madrid", [fileMetadata]);
        Assert.Equal(new DateOnly(2026, 11, 7), legacy.Date);
        Assert.Equal("FILE_METADATA_RELATIVE", legacy.Basis);

        var structured = ResolveSemantic("tomorrow", "The visit will be tomorrow.",
            Temporal("RELATIVE_DAY", "ACTIVITY", relativeOffsetDays: 1),
            "Europe/Madrid", [fileMetadata]);
        Assert.Equal(new DateOnly(2026, 11, 7), structured.Date);
        Assert.Equal("FILE_METADATA_RELATIVE", structured.Basis);
    }

    [Fact]
    public void Resolves_a_compound_relative_day_and_weekday_from_the_system_clock_when_other_references_are_absent()
    {
        var systemNow = new DateTimeOffset(2023, 10, 9, 10, 0, 0, TimeSpan.Zero);
        var temporal = Temporal("RELATIVE_DAY", "COMMITMENT", relativeOffsetDays: 1, weekday: "TUESDAY");

        var coherent = ResolveSemantic("ma\u00f1ana martes", "Ma\u00f1ana martes debo enviar un correo.",
            temporal, "Europe/Madrid", [], systemNow);
        var inconsistent = ResolveSemantic("ma\u00f1ana mi\u00e9rcoles", "Ma\u00f1ana mi\u00e9rcoles debo enviar un correo.",
            temporal with { Weekday = "WEDNESDAY" }, "Europe/Madrid", [], systemNow);

        Assert.Equal(new DateOnly(2023, 10, 10), coherent.Date);
        Assert.Equal("SYSTEM_TIMESTAMP_RELATIVE", coherent.Basis);
        Assert.Equal(new DateOnly(2023, 10, 10), inconsistent.Date);
        Assert.Equal("temporal_cue_conflict", inconsistent.WarningCode);
    }

    [Fact]
    public void Uses_clip_upload_timestamp_before_the_system_clock_for_relative_dates()
    {
        var uploadedAt = new DateTimeOffset(2023, 10, 9, 10, 0, 0, TimeSpan.Zero);
        var clip = new PrivateNoteClipCaptureTime(ClipId, null, null, uploadedAt);
        var result = ResolveSemantic("ma\u00f1ana martes", "Ma\u00f1ana martes debo enviar un correo.",
            Temporal("RELATIVE_DAY", "COMMITMENT", relativeOffsetDays: 1, weekday: "TUESDAY"),
            "Europe/Madrid", [clip], new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero));

        Assert.Equal(new DateOnly(2023, 10, 10), result.Date);
        Assert.Equal("SYSTEM_TIMESTAMP_RELATIVE", result.Basis);
    }

    [Fact]
    public void Explicit_absolute_activity_date_overrides_file_modification_date()
    {
        var fileMetadata = new PrivateNoteClipCaptureTime(ClipId, null,
            new DateTimeOffset(2026, 11, 5, 23, 30, 0, TimeSpan.Zero));

        var result = Resolve("5 de noviembre de 2026", "I visited on 5 de noviembre de 2026.",
            "EXPLICIT", "Europe/Madrid", [fileMetadata]);

        Assert.Equal(new DateOnly(2026, 11, 5), result.Date);
        Assert.Equal("EXPLICIT_ABSOLUTE", result.Basis);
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
        Assert.Equal(new DateOnly(2026, 11, 16), conflict.Date);
    }

    [Fact]
    public void Resolves_an_exclusive_before_one_week_commitment_deadline_from_the_clip_capture()
    {
        var capture = new PrivateNoteClipCaptureTime(ClipId, new DateTimeOffset(2026, 11, 5, 10, 0, 0, TimeSpan.Zero));
        var result = ResolveSemantic("antes de una semana", "Enviar la oferta antes de una semana.",
            Temporal("RELATIVE_DURATION", "COMMITMENT", "BEFORE", relativeAmount: 1,
                relativeUnit: "WEEK", relatedItemIndex: 0), "Europe/Madrid", [capture]);

        Assert.Equal(new DateOnly(2026, 11, 11), result.Date);
        Assert.Equal(new DateOnly(2026, 11, 12), result.BoundaryDate);
        Assert.Equal("BEFORE", result.Interpretation);
        Assert.Equal("CAPTURE_TIMESTAMP_RELATIVE_DURATION", result.Basis);
    }

    [Fact]
    public void Resolves_next_weekday_by_convention_and_a_future_this_week_day()
    {
        var capture = new PrivateNoteClipCaptureTime(ClipId, new DateTimeOffset(2026, 11, 2, 10, 0, 0, TimeSpan.Zero));
        var thisFriday = ResolveSemantic("este viernes", "La visita será este viernes.",
            Temporal("WEEKDAY", "ACTIVITY", weekday: "FRIDAY", weekdayQualifier: "THIS", relatedItemIndex: 0), "Europe/Madrid", [capture]);
        Assert.Equal(new DateOnly(2026, 11, 6), thisFriday.Date);

        var nextTuesday = ResolveSemantic("el próximo martes", "La visita será el próximo martes.",
            Temporal("WEEKDAY", "ACTIVITY", weekday: "TUESDAY", weekdayQualifier: "NEXT", relatedItemIndex: 0), "Europe/Madrid", [capture]);
        Assert.Equal(new DateOnly(2026, 11, 3), nextTuesday.Date);
        Assert.Equal("MEDIUM", nextTuesday.Confidence);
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
        Assert.Equal(new TimeOnly(16, 0), mismatch.Time);
    }

    [Fact]
    public void Resolves_relative_commitment_deadlines_from_the_activity_date()
    {
        var activityDate = new DateOnly(2026, 11, 7);
        var beforeWeek = ResolveSemantic("antes de una semana", "Enviar la oferta antes de una semana.",
            Temporal("RELATIVE_DURATION", "COMMITMENT", "BEFORE", relativeAmount: 1,
                relativeUnit: "WEEK", relatedItemIndex: 0), "Europe/Madrid", [], activityDateReference: activityDate);
        var nextMonday = ResolveSemantic("el lunes que viene", "Enviar las fichas el lunes que viene.",
            Temporal("WEEKDAY", "COMMITMENT", weekday: "MONDAY", weekdayQualifier: "NEXT", relatedItemIndex: 0),
            "Europe/Madrid", [], activityDateReference: activityDate);
        var followingMonday = ResolveSemantic("el lunes que viene", "Enviar las fichas el lunes que viene.",
            Temporal("WEEKDAY", "COMMITMENT", weekday: "MONDAY", weekdayQualifier: "NEXT", relatedItemIndex: 0),
            "Europe/Madrid", [], activityDateReference: new DateOnly(2026, 11, 9));
        var noLaterThanMonday = ResolveSemantic("como tarde el lunes que viene",
            "Enviar las fichas como tarde el lunes que viene.",
            Temporal("WEEKDAY", "COMMITMENT", "ON_OR_BEFORE", weekday: "MONDAY", weekdayQualifier: "NEXT", relatedItemIndex: 0),
            "Europe/Madrid", [], activityDateReference: activityDate);

        Assert.Equal(new DateOnly(2026, 11, 13), beforeWeek.Date);
        Assert.Equal(new DateOnly(2026, 11, 14), beforeWeek.BoundaryDate);
        Assert.Equal("ACTIVITY_DATE_RELATIVE_DURATION", beforeWeek.Basis);
        Assert.Equal(new DateOnly(2026, 11, 9), nextMonday.Date);
        Assert.Equal("ACTIVITY_DATE_WEEKDAY", nextMonday.Basis);
        Assert.Equal(new DateOnly(2026, 11, 16), followingMonday.Date);
        Assert.Equal(new DateOnly(2026, 11, 9), noLaterThanMonday.Date);
        Assert.Equal(new DateOnly(2026, 11, 9), noLaterThanMonday.BoundaryDate);
        Assert.Equal("ON_OR_BEFORE", noLaterThanMonday.Interpretation);
    }

    [Fact]
    public void Explicit_commitment_date_still_outranks_the_activity_date_reference()
    {
        var result = ResolveSemantic("12 de noviembre de 2026", "Enviar la oferta el 12 de noviembre de 2026.",
            Temporal("ABSOLUTE_DATE", "COMMITMENT", localDate: "2026-11-12"), "Europe/Madrid", [],
            activityDateReference: new DateOnly(2026, 11, 7));

        Assert.Equal(new DateOnly(2026, 11, 12), result.Date);
        Assert.Equal("EXPLICIT_ABSOLUTE", result.Basis);
    }

    [Fact]
    public void Extracts_start_and_end_times_from_explicit_spanish_visit_wording()
    {
        const string evidence = "La visita ha comenzado sobre las 10 de la ma\u00f1ana y ha terminado a las 11 y media.";

        var times = AiProposalTemporalResolver.ExtractActivityTimes(evidence);

        Assert.Equal(new TimeOnly(10, 0), Assert.Single(times, value => value.Role == "START").Time);
        var end = Assert.Single(times, value => value.Role == "END");
        Assert.Equal(new TimeOnly(11, 30), end.Time);
        Assert.Equal("SAME_ACTIVITY_PERIOD_INFERRED", end.Basis);
    }

    [Fact]
    public void Keeps_an_unperiodized_clock_ambiguous_without_an_explicit_activity_start_period()
    {
        var times = AiProposalTemporalResolver.ExtractActivityTimes("La visita comenz\u00f3 a las 10 y termin\u00f3 a las 11 y media.");

        Assert.Empty(times);
        Assert.Empty(AiProposalTemporalResolver.ExtractActivityTimes("La visita se realiz\u00f3 a las 11 y media."));
    }

    [Fact]
    public void Extracts_numeric_activity_times_without_double_counting_the_hour()
    {
        var times = AiProposalTemporalResolver.ExtractActivityTimes("La visita comenz\u00f3 a las 10:15 y termin\u00f3 a las 11:30.");

        Assert.Equal(new TimeOnly(10, 15), Assert.Single(times, value => value.Role == "START").Time);
        Assert.Equal(new TimeOnly(11, 30), Assert.Single(times, value => value.Role == "END").Time);
    }

    [Theory]
    [InlineData("sobre las 10 de la ma\u00f1ana", true)]
    [InlineData("11 y media", true)]
    [InlineData("10:30", true)]
    [InlineData("ma\u00f1ana a las 10", false)]
    [InlineData("5 de noviembre de 2026", false)]
    [InlineData("5", false)]
    public void Distinguishes_time_only_extraction_items_from_date_references(string text, bool expected)
    {
        Assert.Equal(expected, AiProposalTemporalResolver.IsTimeOnlyReference(text));
    }

    [Fact]
    public void Resolves_an_unperiodized_end_only_from_the_same_activitys_explicit_start_period()
    {
        const string evidence = "La visita ha comenzado sobre las 10 de la ma\u00f1ana y ha terminado a las 11 y media.";
        var result = ResolveSemantic("a las 11 y media", evidence,
            Temporal("TIME_OF_DAY", "ACTIVITY", timeRole: "END", localTime: "11:30:00", relatedItemIndex: 0),
            "Europe/Madrid", []);

        Assert.Equal(new TimeOnly(11, 30), result.Time);
    }

    [Fact]
    public void Does_not_trust_a_normalized_date_that_conflicts_with_its_source_evidence()
    {
        var result = ResolveSemantic("5 de noviembre de 2026", "Visité al cliente el 5 de noviembre de 2026.",
            Temporal("ABSOLUTE_DATE", "ACTIVITY", localDate: "2026-11-06", relatedItemIndex: 0), "Europe/Madrid", []);

        Assert.Equal(new DateOnly(2026, 11, 5), result.Date);
    }

    private static AiProposalTemporalResolution ResolveSemantic(string text, string evidence,
        AiTemporalInterpretation temporal, string timeZoneId, IReadOnlyList<PrivateNoteClipCaptureTime> captureTimes,
        DateTimeOffset? systemNowUtc = null, DateOnly? activityDateReference = null) =>
        AiProposalTemporalResolver.Resolve(text, evidence, "EXPLICIT", ClipId, temporal, timeZoneId, captureTimes,
            systemNowUtc, activityDateReference);

    private static AiTemporalInterpretation Temporal(string kind, string target, string constraint = "EXACT",
        string? localDate = null, int? relativeOffsetDays = null, int? relativeAmount = null,
        string? relativeUnit = null, string? weekday = null, string? weekdayQualifier = null,
        string? localTime = null, string timeRole = "NOT_APPLICABLE", int? relatedItemIndex = 0,
        int? corroboratingDayOfMonth = null) => new(kind, target, constraint, localDate, null, relativeOffsetDays,
        relativeAmount, relativeUnit, weekday, weekdayQualifier, localTime, timeRole, relatedItemIndex, corroboratingDayOfMonth);

    private static AiProposalTemporalResolution Resolve(string text, string evidence, string certainty,
        string timeZoneId, IReadOnlyList<PrivateNoteClipCaptureTime> captureTimes, DateTimeOffset? systemNowUtc = null) =>
        AiProposalTemporalResolver.Resolve(text, evidence, certainty, ClipId, timeZoneId, captureTimes, systemNowUtc);
}
