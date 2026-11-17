using System.Text.RegularExpressions;

namespace Dictatia.Api.AssistantQueries.Application;

public sealed class FakeAssistantQueryIntentInterpreter : IAssistantQueryIntentInterpreter
{
    private static readonly Regex NumberOfDays = new(@"\b(?<days>\d{1,3})\s*(?:days?|d[ií]as?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public Task<AssistantQueryInterpretation> InterpretAsync(string queryText, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var text = queryText.Trim();
        var personal = Regex.IsMatch(text, @"\b(my|mine|I|me|mis|m[ií]as?|tengo|asignad[oa]s? a m[ií])\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var scope = personal ? AssistantQueryScope.PERSONAL : AssistantQueryScope.TEAM;
        var days = int.TryParse(NumberOfDays.Match(text).Groups["days"].Value, out var parsedDays) ? parsedDays : (int?)null;

        AssistantQueryIntent intent;
        if (ContainsAny(text, "create", "record", "add", "log", "crear", "grabar", "registrar", "añadir", "anotar", "guarda"))
            intent = AssistantQueryIntent.RECORD_INSTRUCTION;
        else if (ContainsAny(text, "commitment", "commitments", "task", "tasks", "compromiso", "compromisos", "tarea", "tareas") &&
                 ContainsAny(text, "pending", "open", "overdue", "pendiente", "pendientes", "vencid", "abierto", "abiertos"))
            intent = AssistantQueryIntent.PENDING_COMMITMENTS;
        else if (ContainsAny(text, "customer", "customers", "cliente", "clientes") &&
                 ContainsAny(text, "without activity", "no activity", "no visit", "inactive", "sin actividad", "sin visitas", "no visitad", "hace"))
            intent = AssistantQueryIntent.CUSTOMER_ACTIVITY_GAPS;
        else if (ContainsAny(text, "last visit", "latest visit", "última visita", "ultima visita", "último contacto", "ultimo contacto"))
            intent = AssistantQueryIntent.CUSTOMER_LAST_VISIT;
        else if (ContainsAny(text, "recent visit", "recent visits", "recent activity", "visita reciente", "visitas recientes", "actividades recientes", "últimas visitas", "ultimas visitas"))
            intent = AssistantQueryIntent.RECENT_VISITS;
        else
            intent = AssistantQueryIntent.AMBIGUOUS;

        var overdueOnly = ContainsAny(text, "overdue", "vencid", "fuera de plazo");
        return Task.FromResult(new AssistantQueryInterpretation(intent, scope, days, OverdueOnly: overdueOnly));
    }

    private static bool ContainsAny(string value, params string[] candidates) =>
        candidates.Any(candidate => value.Contains(candidate, StringComparison.OrdinalIgnoreCase));
}