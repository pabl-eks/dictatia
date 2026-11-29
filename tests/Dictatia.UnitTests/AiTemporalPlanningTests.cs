using System.Text.Json;
using Dictatia.Api.AIProcessing.Application;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class AiTemporalPlanningTests
{
    private static readonly Guid ClipId = Guid.NewGuid();

    [Theory]
    [InlineData("dentro de una semana", "2026-11-14")]
    [InlineData("dentro de dos semanas", "2026-11-21")]
    [InlineData("en diez días", "2026-11-17")]
    [InlineData("el lunes que viene", "2026-11-09")]
    [InlineData("el próximo viernes", "2026-11-13")]
    [InlineData("el día 9 del mes que viene", "2026-12-09")]
    [InlineData("a principios del mes que viene", "2026-12-04")]
    [InlineData("durante las próximas dos semanas", "2026-11-21")]
    public void Preloads_supported_operational_dates(string text, string expected)
    {
        var result = Resolve(text);
        Assert.Equal(DateOnly.Parse(expected), result.Date);
    }

    [Theory]
    [InlineData(2026, 5, 1, "MEDIUM")]
    [InlineData(2026, 10, 2, "MEDIUM")]
    [InlineData(2026, 4, 3, "MEDIUM")]
    [InlineData(2026, 12, 4, "MEDIUM")]
    [InlineData(2026, 6, 5, "HIGH")]
    [InlineData(2026, 11, 6, "HIGH")]
    [InlineData(2026, 8, 7, "HIGH")]
    public void First_friday_keeps_approximation_even_when_operational_confidence_is_high(int year, int month, int day, string confidence)
    {
        var names = new[] { "", "enero", "febrero", "marzo", "abril", "mayo", "junio", "julio", "agosto", "septiembre", "octubre", "noviembre", "diciembre" };
        var text = $"durante la primera semana de {names[month]} de {year}";
        var result = Resolve(text);
        Assert.Equal(new DateOnly(year, month, day), result.Date);
        Assert.Equal("APPROXIMATE_PERIOD", result.Interpretation);
        var json = System.Text.Json.JsonSerializer.SerializeToElement(result, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        Assert.Equal(confidence, json.GetProperty("confidence").GetString());
        Assert.Equal("APPROXIMATE", json.GetProperty("dateKind").GetString());
    }

    [Fact]
    public void Calendar_rollover_and_same_weekday_use_the_next_occurrence()
    {
        Assert.Equal(new DateOnly(2027, 1, 9), Resolve("el día 9 del mes que viene", new(2026, 12, 28)).Date);
        Assert.Equal(new DateOnly(2026, 11, 16), Resolve("el lunes que viene", new(2026, 11, 9)).Date);
        Assert.Equal(new DateOnly(2026, 11, 20), Resolve("el próximo viernes", new(2026, 11, 13)).Date);
        Assert.Equal(new DateOnly(2026, 11, 13), Resolve("antes de una semana").Date);
        Assert.Equal(new DateOnly(2026, 11, 14), Resolve("como tarde dentro de una semana").Date);
        Assert.Equal(new DateOnly(2026, 11, 13), Resolve("el viernes de la semana que viene", new(2026, 11, 3)).Date);
    }

    [Fact]
    public void Confidence_uses_the_actual_reference_and_keeps_source_certainty_distinct()
    {
        var reference = new DateOnly(2026, 11, 7);
        const string relative = "dentro de una semana";
        var fileBased = AiProposalTemporalResolver.Resolve(relative, relative, "EXPLICIT", ClipId, "Europe/Madrid", [],
            activityDateReference: reference, activityDateReferenceSource: "FILE_METADATA_HINT");
        Assert.Equal("MEDIUM", fileBased.Confidence);
        Assert.Equal("CALCULATED", fileBased.DateKind);
        Assert.Equal("FILE_METADATA_HINT", fileBased.ReferenceSource);
        Assert.Contains("unverified", fileBased.Explanation, StringComparison.Ordinal);
        Assert.Equal(new[] { "calendar_day_calculation", "unverified_file_metadata" }, fileBased.ExplanationMessages!.Select(message => message.Code));
        const string absolute = "9 de diciembre de 2026";
        var spoken = AiProposalTemporalResolver.Resolve(absolute, absolute, "EXPLICIT", ClipId, "Europe/Madrid", [],
            activityDateReference: reference, activityDateReferenceSource: "FILE_METADATA_HINT");
        Assert.Equal("HIGH", spoken.Confidence);
        Assert.Equal("EXACT", spoken.DateKind);
        Assert.Null(spoken.ReferenceSource);
        var uncertain = AiProposalTemporalResolver.Resolve(absolute, absolute, "UNCERTAIN", ClipId, "Europe/Madrid", []);
        Assert.Equal(spoken.Date, uncertain.Date);
        Assert.Equal("MEDIUM", uncertain.Confidence);
        Assert.Equal(new[] { "stated_in_source", "uncertain_interpretation" }, uncertain.ExplanationMessages!.Select(message => message.Code));
    }

    [Theory]
    [InlineData("el día 15", "contextual_calendar_components", null)]
    [InlineData("el día 9 del mes que viene", "day_in_following_month", null)]
    [InlineData("a principios del mes que viene", "early_next_month", null)]
    [InlineData("durante las próximas dos semanas", "operational_follow_up_window", 14)]
    [InlineData("durante la primera semana de diciembre", "first_week_of_month", null)]
    public void Localizable_messages_describe_the_existing_date_resolution(string text, string code, int? days)
    {
        var result = Resolve(text);

        Assert.NotNull(result.Date);
        Assert.Equal(new AiProposalTemporalExplanation(code, days), Assert.Single(result.ExplanationMessages!));
        Assert.False(string.IsNullOrWhiteSpace(result.Explanation));
    }

    [Fact]
    public void Historical_proposals_keep_their_serialized_shape_when_saved_without_message_codes()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var historical = new AiProposalTemporalSuggestion(Guid.NewGuid(), "day 15", "Fictional visit on day 15.", "EXPLICIT",
            ClipId, "ACTIVITY", null, new DateOnly(2026, 11, 15), "EXACT", null, "CONTEXTUAL_DATE", "PROPOSED",
            Explanation: "Historical English explanation.");

        var json = JsonSerializer.SerializeToElement(historical, options);

        Assert.False(json.TryGetProperty("explanationMessages", out _));
        Assert.Equal(historical.Explanation, json.GetProperty("explanation").GetString());
        Assert.Null(json.Deserialize<AiProposalTemporalSuggestion>(options)!.ExplanationMessages);
    }

    private static AiProposalTemporalResolution Resolve(string text, DateOnly? reference = null) =>
        AiProposalTemporalResolver.Resolve(text, text, "EXPLICIT", ClipId, "Europe/Madrid", [],
            activityDateReference: reference ?? new DateOnly(2026, 11, 7));
}
