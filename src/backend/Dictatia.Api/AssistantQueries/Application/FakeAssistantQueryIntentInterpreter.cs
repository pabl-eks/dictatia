using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Dictatia.Api.AssistantQueries.Application;

public sealed class FakeAssistantQueryIntentInterpreter : IAssistantQueryIntentInterpreter
{
    private static readonly Regex NumberOfDays = new(@"\b(?<days>\d{1,4})\s*(?:days?|dias?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public Task<AssistantQueryInterpretation> InterpretAsync(string queryText, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var text = queryText.Trim();
        var normalized = Normalize(text);
        var personal = Regex.IsMatch(normalized, @"\b(my|mine|i|me|mis|mias?|tengo|asignados?\s+a\s+mi)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var scope = personal ? AssistantQueryScope.PERSONAL : AssistantQueryScope.TEAM;
        var days = int.TryParse(NumberOfDays.Match(normalized).Groups["days"].Value, out var parsedDays) ? parsedDays : (int?)null;
        var hasTemporalCue = AssistantQueryDateRangeResolver.HasTemporalCue(normalized);
        var pastPeriod = ContainsAny(normalized, "last ", "past ", "previous ", "ultimos ", "ultimas ", "hace ", "ayer", "yesterday", "semana pasada", "mes pasado", "trimestre pasado", "ano pasado");

        AssistantQueryIntent intent;
        if (ContainsAny(normalized, "create", "record", "add", "log", "crear", "grabar", "registrar", "anadir", "anotar", "guarda"))
            intent = AssistantQueryIntent.RECORD_INSTRUCTION;
        else if (ContainsAny(normalized, "commitment", "commitments", "task", "tasks", "compromiso", "compromisos", "tarea", "tareas") &&
                 (ContainsAny(normalized, "pending", "open", "overdue", "pendiente", "pendientes", "vencid", "abierto", "abiertos", "due", "vence") || personal || hasTemporalCue))
            intent = AssistantQueryIntent.PENDING_COMMITMENTS;
        else if (ContainsAny(normalized, "customer", "customers", "cliente", "clientes") &&
                 ContainsAny(normalized, "without activity", "no activity", "no visit", "inactive", "sin actividad", "sin visitas", "no visitad", "hace"))
            intent = AssistantQueryIntent.CUSTOMER_ACTIVITY_GAPS;
        else if (ContainsAny(normalized, "last visit", "latest visit", "ultima visita", "ultimo contacto"))
            intent = AssistantQueryIntent.CUSTOMER_LAST_VISIT;
        else if (ContainsAny(normalized, "recent visit", "recent visits", "recent activity", "visita reciente", "visitas recientes", "actividades recientes", "ultimas visitas", "completed visit", "completed visits", "visitas completadas", "activities happened", "visitas realizadas") ||
                 (hasTemporalCue && pastPeriod && ContainsAny(normalized, "activity", "activities", "visit", "visits", "actividad", "actividades", "visita", "visitas")))
            intent = AssistantQueryIntent.RECENT_VISITS;
        else if (ContainsAny(normalized, "activity", "activities", "visit", "visits", "actividad", "actividades", "visita", "visitas") &&
                 (ContainsAny(normalized, "scheduled", "planned", "upcoming", "programad", "previst", "agendad", "this week", "next week", "this month", "next month", "this quarter", "next quarter", "esta semana", "este mes", "este trimestre", "semana que viene", "proxima semana", "proximo mes", "proximo trimestre") ||
                  (hasTemporalCue && personal && !pastPeriod)))
            intent = AssistantQueryIntent.UPCOMING_ACTIVITIES;
        else
            intent = AssistantQueryIntent.AMBIGUOUS;

        var overdueOnly = ContainsAny(normalized, "overdue", "vencid", "fuera de plazo");
        return Task.FromResult(new AssistantQueryInterpretation(intent, scope, days, OverdueOnly: overdueOnly));
    }

    private static bool ContainsAny(string value, params string[] candidates) =>
        candidates.Any(candidate => value.Contains(candidate, StringComparison.OrdinalIgnoreCase));

    private static string Normalize(string value)
    {
        var decomposed = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
                builder.Append(char.ToLowerInvariant(character));
        return builder.ToString().Normalize(NormalizationForm.FormC);
    }
}
