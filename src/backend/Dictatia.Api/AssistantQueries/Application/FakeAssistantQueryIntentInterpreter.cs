using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Dictatia.Api.AssistantQueries.Application;

public sealed class FakeAssistantQueryIntentInterpreter : IAssistantQueryIntentInterpreter
{
    private static readonly Regex NumberOfDays = new(@"\b(?<days>\d{1,4})\s*(?:days?|dias?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex FollowUp = new(@"^[\p{P}\s]*(?:and|what about|how about|y|que hay de|y que|tambien|also|those|them|that|it|eso|esa|ese|ellos|ellas)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public Task<AssistantQueryInterpretation> InterpretAsync(string queryText, CancellationToken cancellationToken)
        => InterpretCoreAsync(queryText, null, cancellationToken);

    public Task<AssistantQueryInterpretation> InterpretAsync(string queryText, AssistantQueryConversationContext? conversationContext, CancellationToken cancellationToken)
        => InterpretCoreAsync(queryText, conversationContext, cancellationToken);

    private static Task<AssistantQueryInterpretation> InterpretCoreAsync(string queryText,
        AssistantQueryConversationContext? conversationContext, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var text = queryText.Trim();
        var current = Normalize(text);
        var isFollowUp = conversationContext is not null && FollowUp.IsMatch(current);
        var currentPersonal = Regex.IsMatch(current, @"\b(my|mine|i|me|mis|mias|mios|tengo|asignados\s+a\s+mi)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var currentTeam = Regex.IsMatch(current, @"\b(team|our|we|us|equipo|nuestro|nuestra|tenemos)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var priorPersonal = isFollowUp && conversationContext?.Scope == AssistantQueryScope.PERSONAL;
        var scope = currentPersonal || (!currentTeam && priorPersonal) ? AssistantQueryScope.PERSONAL : AssistantQueryScope.TEAM;
        var days = int.TryParse(NumberOfDays.Match(current).Groups["days"].Value, out var parsedDays) ? parsedDays : (int?)null;
        var hasTemporalCue = AssistantQueryDateRangeResolver.HasTemporalCue(current);
        var pastPeriod = ContainsAny(current, "last ", "past ", "previous ", "ultimos ", "ultimas ", "hace ", "ayer", "yesterday", "semana pasada", "mes pasado", "trimestre pasado", "ano pasado");
        var calls = ContainsAny(current, "call", "calls", "phone", "llamada", "llamadas");
        var visits = ContainsAny(current, "visit", "visits", "visita", "visitas");

        AssistantQueryIntent intent;
        if (ContainsAny(current, "create", "record", "add", "log", "crear", "grabar", "registrar", "anadir", "anotar", "guarda"))
            intent = AssistantQueryIntent.RECORD_INSTRUCTION;
        else if (ContainsAny(current, "commitment", "commitments", "task", "tasks", "compromiso", "compromisos", "tarea", "tareas") &&
                 (ContainsAny(current, "pending", "open", "overdue", "pendiente", "pendientes", "vencid", "abierto", "abiertos", "due", "vence") || currentPersonal || hasTemporalCue))
            intent = AssistantQueryIntent.PENDING_COMMITMENTS;
        else if (ContainsAny(current, "customer", "customers", "cliente", "clientes") &&
                 ContainsAny(current, "without activity", "no activity", "no visit", "inactive", "sin actividad", "sin visitas", "no visitad"))
            intent = AssistantQueryIntent.CUSTOMER_ACTIVITY_GAPS;
        else if (calls && ContainsAny(current, "last call", "latest call", "last phone call", "ultima llamada", "ultimo llamado", "ultima llamada telefonica"))
            intent = AssistantQueryIntent.CUSTOMER_LAST_CALL;
        else if (visits && ContainsAny(current, "last visit", "latest visit", "ultima visita", "ultimo contacto"))
            intent = AssistantQueryIntent.CUSTOMER_LAST_VISIT;
        else if (calls && (ContainsAny(current, "recent call", "recent calls", "calls made", "completed calls", "did the team", "ha hecho", "hizo", "realizad", "llamada reciente", "llamadas recientes", "llamadas realizadas", "llamadas completadas") || hasTemporalCue && pastPeriod))
            intent = AssistantQueryIntent.RECENT_CALLS;
        else if (visits && (ContainsAny(current, "recent visit", "recent visits", "recent activity", "visita reciente", "visitas recientes", "actividades recientes", "ultimas visitas", "completed visit", "completed visits", "visitas completadas", "activities happened", "visitas realizadas", "ha visitado", "ha completado", "did the team") || hasTemporalCue && pastPeriod))
            intent = AssistantQueryIntent.RECENT_VISITS;
        else if (ContainsAny(current, "activity", "activities", "visit", "visits", "call", "calls", "actividad", "actividades", "visita", "visitas", "llamada", "llamadas") &&
                 (ContainsAny(current, "scheduled", "planned", "upcoming", "programad", "previst", "agendad", "esta semana", "este mes", "este trimestre", "semana que viene", "proxima semana", "proximo mes", "proximo trimestre", "next week", "next month", "next quarter") || hasTemporalCue && !pastPeriod))
            intent = AssistantQueryIntent.UPCOMING_ACTIVITIES;
        else if (isFollowUp && conversationContext?.Intent is AssistantQueryIntent.RECENT_VISITS or AssistantQueryIntent.RECENT_CALLS && calls)
            intent = AssistantQueryIntent.RECENT_CALLS;
        else if (isFollowUp && conversationContext?.Intent is AssistantQueryIntent.RECENT_VISITS or AssistantQueryIntent.RECENT_CALLS && visits)
            intent = AssistantQueryIntent.RECENT_VISITS;
        else if (isFollowUp && conversationContext is not null && !ContainsAny(current, "commitment", "commitments", "task", "tasks", "compromiso", "compromisos", "tarea", "tareas", "activity", "activities", "visit", "visits", "call", "calls", "customer", "customers", "actividad", "actividades", "visita", "visitas", "llamada", "llamadas", "cliente", "clientes"))
            intent = conversationContext.Intent;
        else
            intent = AssistantQueryIntent.AMBIGUOUS;

        var overdueOnly = ContainsAny(current, "overdue", "vencid", "fuera de plazo");
        var activityType = calls ? AssistantQueryActivityType.CALL : visits ? AssistantQueryActivityType.VISIT : (AssistantQueryActivityType?)null;
        if (isFollowUp && activityType is null)
            activityType = conversationContext?.ActivityType;
        var referenceOrdinal = intent is AssistantQueryIntent.CUSTOMER_LAST_CALL or AssistantQueryIntent.CUSTOMER_LAST_VISIT ? ParseOrdinal(current) : null;
        if (referenceOrdinal is { } ordinal && conversationContext?.CustomerReferences.All(reference => reference.Ordinal != ordinal) == true)
            referenceOrdinal = null;

        string? customerName = null;
        if (intent is AssistantQueryIntent.CUSTOMER_LAST_CALL or AssistantQueryIntent.CUSTOMER_LAST_VISIT && referenceOrdinal is null)
        {
            var marker = calls ? (current.IndexOf(" with ", StringComparison.Ordinal) >= 0 ? " with " : " de ") : (current.IndexOf(" for ", StringComparison.Ordinal) >= 0 ? " for " : " de ");
            var markerIndex = current.IndexOf(marker, StringComparison.Ordinal);
            if (markerIndex >= 0)
            {
                var name = text[(markerIndex + marker.Length)..].Trim().TrimEnd('?', '.', ' ');
                if (name.Length is > 0 and <= 100) customerName = name;
            }
        }

        return Task.FromResult(new AssistantQueryInterpretation(intent, scope, days, customerName, overdueOnly, activityType, referenceOrdinal));
    }

    private static int? ParseOrdinal(string value)
    {
        if (ContainsAny(value, "second", "2nd", "segundo", "segunda")) return 2;
        if (ContainsAny(value, "first", "1st", "primero", "primera")) return 1;
        if (ContainsAny(value, "third", "3rd", "tercero", "tercera")) return 3;
        var match = Regex.Match(value, @"\b(?<ordinal>\d{1,2})(?:st|nd|rd|th)?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return int.TryParse(match.Groups["ordinal"].Value, out var ordinal) && ordinal is >= 1 and <= 10 ? ordinal : null;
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
