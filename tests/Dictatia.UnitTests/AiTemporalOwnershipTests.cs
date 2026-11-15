using Dictatia.Api.AIProcessing.Application;
using Dictatia.Api.AIProcessing.Infrastructure;
using Microsoft.Extensions.Options;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class AiTemporalOwnershipTests
{
    private static readonly Guid ClipId = Guid.NewGuid();
    private const string Offer = "Prepararé y enviaré a Nora la oferta de treinta filtros antes de una semana.";
    private const string Sheets = "Enviaré a Iván las fichas de dos válvulas como tarde el lunes que viene.";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Crossed_same_clip_links_are_preserved_unresolved_without_moving_other_indexes(bool reverse)
    {
        var actions = reverse ? new[] { Action(Sheets), Action(Offer) } : new[] { Action(Offer), Action(Sheets) };
        var offerIndex = reverse ? 3 : 1;
        AiExtractedCommercialItem[] items = [Mention(), actions[0], Signal(), actions[1], Date("antes de una semana", Offer, offerIndex),
            Date("como tarde el lunes que viene", Sheets, offerIndex)];
        var result = Complete(items);
        Assert.Equal(items.Length, result.Extraction!.Items.Count);
        Assert.Equal(offerIndex, result.Extraction.Items[4].Interpretation!.Temporal!.RelatedItemIndex);
        Assert.Null(result.Extraction.Items[5].Interpretation!.Temporal!.RelatedItemIndex);
        Assert.Equal("UNRESOLVED", result.Extraction.Items[5].Interpretation!.Temporal!.Target);
        Assert.Equal(Sheets, result.Extraction.Items[5].Evidence);
        Assert.Contains("temporal_link_unresolved", result.Warnings!);
    }

    [Fact]
    public void Equal_deadlines_keep_separate_relationships_and_pronoun_context_is_supported()
    {
        const string first = "Enviaré a Nora el catálogo de filtros el martes.";
        const string second = "Enviaré a Nora las fichas de válvulas el martes.";
        const string pronoun = "Nora solicita el certificado de los filtros. Se lo enviaré el viernes.";
        var result = Complete([Action(first), Mention(), Action(second), Action(pronoun),
            Date("el martes", first, 0), Date("el martes", second, 2), Date("el viernes", pronoun, 3)]);
        Assert.Equal(new int?[] { 0, 2, 3 }, result.Extraction!.Items.Skip(4).Select(item => item.Interpretation!.Temporal!.RelatedItemIndex));
    }

    [Fact]
    public void Generic_words_or_a_person_name_alone_cannot_establish_ownership()
    {
        const string first = "Enviaré a Nora la oferta de filtros el martes.";
        const string second = "Enviaré a Nora la oferta de válvulas el viernes.";
        var result = Complete([Action(first), Action(second), Date("el viernes", "Nora el viernes", 0)]);
        Assert.Null(result.Extraction!.Items[2].Interpretation!.Temporal!.RelatedItemIndex);
        var uniqueRecipient = Complete([Action(first), Action(second.Replace("Nora", "Iván", StringComparison.Ordinal)),
            Date("el viernes", "Nora el viernes", 0)]);
        Assert.Null(uniqueRecipient.Extraction!.Items[2].Interpretation!.Temporal!.RelatedItemIndex);
    }

    [Fact]
    public void Conflicting_day_and_duration_keep_a_contextual_proposal_and_relative_alternative()
    {
        const string phrase = "el día 16 como tarde, es decir, en diez días";
        var temporal = new AiTemporalInterpretation("RELATIVE_DURATION", "COMMITMENT", "ON_OR_BEFORE", null, null,
            null, 10, "DAY", null, null, null, "NOT_APPLICABLE", 0, 16);
        var result = AiProposalTemporalResolver.Resolve(phrase, $"Daré una respuesta {phrase}.", "EXPLICIT", ClipId,
            temporal, "Europe/Madrid", [], activityDateReference: new DateOnly(2026, 11, 7));
        Assert.Equal(new DateOnly(2026, 11, 16), result.Date);
        var json = System.Text.Json.JsonSerializer.SerializeToElement(result, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        Assert.Equal("2026-11-17", json.GetProperty("alternativeDateLocal").GetString());
        Assert.Equal("day_duration_conflict", json.GetProperty("warningCode").GetString());
    }

    [Fact]
    public void Agreeing_cues_have_no_warning_and_rollover_uses_a_provisional_contextual_candidate()
    {
        const string phrase = "el día 16 como tarde, es decir, en diez días";
        var temporal = new AiTemporalInterpretation("RELATIVE_DURATION", "COMMITMENT", "ON_OR_BEFORE", null, null,
            null, 10, "DAY", null, null, null, "NOT_APPLICABLE", 0, 16);
        var agreeing = AiProposalTemporalResolver.Resolve(phrase, phrase, "EXPLICIT", ClipId, temporal, "Europe/Madrid", [],
            activityDateReference: new DateOnly(2026, 11, 6));
        Assert.Equal(new DateOnly(2026, 11, 16), agreeing.Date);
        Assert.Null(agreeing.WarningCode);
        var insufficient = AiProposalTemporalResolver.Resolve(phrase, phrase, "EXPLICIT", ClipId, temporal, "Europe/Madrid", [],
            activityDateReference: new DateOnly(2026, 10, 31));
        Assert.Equal(new DateOnly(2026, 11, 16), insufficient.Date);
        Assert.Equal("day_duration_conflict", insufficient.WarningCode);
        Assert.Equal(new DateOnly(2026, 11, 10), insufficient.AlternativeDateLocal);
        var unavailable = AiProposalTemporalResolver.Resolve(phrase, phrase, "EXPLICIT", ClipId, temporal, "Europe/Madrid", []);
        Assert.Null(unavailable.Date);
        const string anotherMonth = "el día 16 de diciembre como tarde, es decir, en diez días";
        var monthConflict = AiProposalTemporalResolver.Resolve(anotherMonth, anotherMonth, "EXPLICIT", ClipId, temporal, "Europe/Madrid", [],
            activityDateReference: new DateOnly(2026, 11, 7));
        Assert.Equal(new DateOnly(2026, 12, 16), monthConflict.Date);
        Assert.Equal("day_duration_conflict", monthConflict.WarningCode);
    }

    [Fact]
    public void Shared_verbs_and_recipients_do_not_move_deadlines_between_deliverables()
    {
        const string first = "Enviaré a Nora la ficha de filtros el martes.";
        const string second = "Enviaré a Nora la ficha de válvulas el viernes.";
        var result = Complete([Action(first), Action(second), Date("el viernes", second, 0), Date("el martes", first, 0)]);
        Assert.Null(result.Extraction!.Items[2].Interpretation!.Temporal!.RelatedItemIndex);
        Assert.Equal(0, result.Extraction.Items[3].Interpretation!.Temporal!.RelatedItemIndex);
    }

    [Fact]
    public void Historical_whole_clip_evidence_can_use_supported_object_words_to_distinguish_customer_actions()
    {
        const string transcript = "Acordamos enviar una oferta de 40 válvulas el martes; su equipo confirmará internamente.";
        var internalAction = Action(transcript) with { Text = "Enviar una oferta de 40 válvulas" };
        var customerAction = Action(transcript) with { Text = "su equipo confirmará internamente", Interpretation = new(null, null, "CUSTOMER", "UNCONFIRMED", null, null, null) };
        var result = Complete([internalAction, customerAction, Date("el martes", transcript, 0)]);
        Assert.Equal(0, result.Extraction!.Items[2].Interpretation!.Temporal!.RelatedItemIndex);
        Assert.Equal("CUSTOMER", result.Extraction.Items[1].Interpretation!.ActorRole);
    }

    private static AiJobMultiClipResult Complete(IReadOnlyList<AiExtractedCommercialItem> items)
    {
        var validator = new AiJobResultValidator(Options.Create(new AiJobResultLimitsOptions()));
        var lease = new AiJobLease(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), [ClipId], new string('a', 64),
            Guid.NewGuid(), 1, 1, 1, DateTime.UtcNow.AddMinutes(2));
        var transcript = string.Join(" ", items.Select(item => item.Evidence).Distinct());
        Assert.True(validator.TryAppendTranscription(validator.CreateEmptyPartial(lease), lease, ClipId,
            new AiTranscriptionOutput(transcript, "fake", "fake"), out var partial, out _));
        Assert.True(validator.TryComplete(partial!, lease, new AiExtractionOutput("Fictional summary", [], items,
            "fictional-v3", "fake", "fake", 3), out var completed, out _));
        return completed!;
    }

    private static AiExtractedCommercialItem Mention() => new("CONTACT_MENTION", "Nora", "Nora", "EXPLICIT", ClipId);
    private static AiExtractedCommercialItem Signal() => new("COMMERCIAL_SIGNAL", "filters", "filters", "EXPLICIT", ClipId);
    private static AiExtractedCommercialItem Action(string evidence) => new("PENDING_ACTION", "Normalized fictional action", evidence,
        "EXPLICIT", ClipId, new(null, null, "SELF", "AGREED", "DELIVERABLE", null, null));
    private static AiExtractedCommercialItem Date(string text, string evidence, int index) => new("DATE", text, evidence, "EXPLICIT", ClipId,
        new(null, null, "NOT_APPLICABLE", "NOT_APPLICABLE", null, null,
            new("RELATIVE_DURATION", "COMMITMENT", "BEFORE", null, null, null, 1, "WEEK", null, null, null, "NOT_APPLICABLE", index, null)));
}
