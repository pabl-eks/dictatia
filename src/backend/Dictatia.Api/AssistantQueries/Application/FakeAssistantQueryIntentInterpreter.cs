using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Dictatia.Api.AssistantQueries.Application;

public sealed class FakeAssistantQueryIntentInterpreter : IAssistantQueryIntentInterpreter
{
    private static readonly Regex NumberOfDays = new(@"\b(?<days>\d{1,4})\s*(?:days?|dias?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex FollowUp = new(@"^[\p{P}\s]*(?:and|what about|how about|y|que hay de|y que|tambien|also|those|them|that|it|eso|esa|ese|ellos|ellas)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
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
        ["ten"] = 10,
        ["eleven"] = 11,
        ["twelve"] = 12,
        ["quince"] = 15,
        ["veinte"] = 20,
        ["treinta"] = 30,
        ["sesenta"] = 60,
        ["noventa"] = 90,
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
        if (conversationContext is not null && ContainsAny(current, "from the candidates", "de los candidatos") &&
            ParseOrdinal(current) is { } candidateOrdinal)
        {
            var selection = conversationContext.PendingCustomerSelection ?? conversationContext;
            var listFilter = selection.Intent is AssistantQueryIntent.PENDING_COMMITMENTS or AssistantQueryIntent.UPCOMING_ACTIVITIES;
            if (listFilter || selection.Intent is AssistantQueryIntent.CUSTOMER_LAST_VISIT or AssistantQueryIntent.CUSTOMER_LAST_CALL)
                return Task.FromResult(new AssistantQueryInterpretation(selection.Intent, selection.Scope,
                    CustomerReferenceOrdinal: candidateOrdinal, Continuity: AssistantQueryContinuity.REFINEMENT,
                    ScopeAction: AssistantQueryScopeAction.PRESERVE, OverdueAction: AssistantQueryOverdueAction.PRESERVE,
                    ActivityAction: AssistantQueryActivityAction.PRESERVE,
                    CustomerFilterAction: listFilter ? AssistantQueryCustomerFilterAction.SET_REFERENCE : AssistantQueryCustomerFilterAction.NONE));
        }

        var isFollowUp = conversationContext is not null && (FollowUp.IsMatch(current) || ContainsAny(current,
            "include team", "include the team", "solo los vencidos", "only overdue", "amplia la busqueda", "expand the search", "increase the search", "increase the searching period", "reduce la busqueda"));
        var currentPersonal = Regex.IsMatch(current, @"\b(my|mine|i|me|mis|mias|mios|tengo|asignados\s+a\s+mi)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var currentTeam = Regex.IsMatch(current, @"\b(team|our|we|us|equipo|nuestro|nuestra|tenemos)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var priorPersonal = isFollowUp && conversationContext?.Scope == AssistantQueryScope.PERSONAL;
        var scope = currentPersonal || (!currentTeam && priorPersonal) ? AssistantQueryScope.PERSONAL : AssistantQueryScope.TEAM;
        var days = int.TryParse(NumberOfDays.Match(current).Groups["days"].Value, out var parsedDays) ? parsedDays : (int?)null;
        var hasTemporalCue = AssistantQueryDateRangeResolver.HasTemporalCue(current);
        var pastPeriod = ContainsAny(current, "last ", "past ", "previous ", "ultimos ", "ultimas ", "hace ", "ayer", "yesterday", "semana pasada", "mes pasado", "trimestre pasado", "ano pasado");
        var calls = Regex.IsMatch(current, @"\b(?:calls?|phone|llamadas?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var visits = Regex.IsMatch(current, @"\b(?:visits?|visitas?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var latestCall = calls && ContainsAny(current, "last call", "latest call", "last phone call", "ultima llamada", "ultimo llamado");

        AssistantQueryIntent intent;
        if (ContainsAny(current, "what can i ask", "what can i do", "what can you do", "how can you help", "que puedes hacer", "que puedo hacer", "que puedo pregunt", "que puedo consultar", "para que sirves"))
            intent = AssistantQueryIntent.CAPABILITY_DISCOVERY;
        else if (ContainsAny(current, "create", "record", "add", "log", "crear", "grabar", "registrar", "anadir", "anotar", "guarda"))
            intent = AssistantQueryIntent.RECORD_INSTRUCTION;
        else if (ContainsAny(current, "commitment", "commitments", "task", "tasks", "compromiso", "compromisos", "tarea", "tareas") &&
                 (ContainsAny(current, "pending", "open", "overdue", "pendiente", "pendientes", "vencid", "abierto", "abiertos", "due", "vence") || currentPersonal || hasTemporalCue))
            intent = AssistantQueryIntent.PENDING_COMMITMENTS;
        else if (ContainsAny(current, "customer", "customers", "cliente", "clientes") &&
                 ContainsAny(current, "without activity", "no activity", "no visit", "inactive", "sin actividad", "sin visitas", "no visitad"))
            intent = AssistantQueryIntent.CUSTOMER_ACTIVITY_GAPS;
        else if (latestCall)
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
        var callCustomerReference = intent == AssistantQueryIntent.CUSTOMER_LAST_CALL && Regex.IsMatch(current,
            @"\b(?:(?:first|second|third|\d{1,2}(?:st|nd|rd|th)) customer|(?:primer(?:o)?|segundo|tercer(?:o)?) cliente|(?:customer|cliente) \d{1,2})\b",
            RegexOptions.CultureInvariant);
        var referenceOrdinal = callCustomerReference || intent == AssistantQueryIntent.CUSTOMER_LAST_VISIT ? ParseOrdinal(current) : null;
        if (intent == AssistantQueryIntent.CUSTOMER_LAST_VISIT && referenceOrdinal is { } ordinal &&
            conversationContext?.CustomerReferences.All(reference => reference.Ordinal != ordinal) == true)
            referenceOrdinal = null;

        var callCustomerSpecified = callCustomerReference;
        string? customerName = null;
        if (intent is AssistantQueryIntent.CUSTOMER_LAST_CALL or AssistantQueryIntent.CUSTOMER_LAST_VISIT && referenceOrdinal is null)
        {
            var marker = Regex.Match(text, calls ? @"\s(with|con|de)\s" : @"\s(for|de)\s", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (marker.Success)
            {
                var name = text[(marker.Index + marker.Length)..].Trim().TrimEnd('?', '.', ' ');
                var dateAfterDe = intent == AssistantQueryIntent.CUSTOMER_LAST_CALL &&
                    marker.Groups[1].Value.Equals("de", StringComparison.OrdinalIgnoreCase) &&
                    AssistantQueryDateRangeResolver.HasTemporalCue(Normalize(name));
                callCustomerSpecified = !dateAfterDe;
                if (!dateAfterDe && name.Length is > 0 and <= 100) customerName = name;
            }
        }

        var temporal = ParseTemporal(current, text, conversationContext, isFollowUp);
        var latestCallAcrossCustomers = intent == AssistantQueryIntent.CUSTOMER_LAST_CALL && !callCustomerSpecified &&
            !(isFollowUp && conversationContext?.CustomerFilterId is not null);
        if (latestCallAcrossCustomers)
        {
            intent = AssistantQueryIntent.RECENT_CALLS;
            if (temporal?.Kind == AssistantQueryTemporalKind.NONE && !isFollowUp)
                temporal = new(AssistantQueryTemporalKind.CLEAR);
        }
        if (intent == AssistantQueryIntent.CUSTOMER_LAST_CALL)
            activityType = null;
        var scopeAction = isFollowUp && !currentPersonal && !currentTeam
            ? AssistantQueryScopeAction.PRESERVE : AssistantQueryScopeAction.SET;
        if (isFollowUp && !currentPersonal && !currentTeam && conversationContext is not null)
            scope = conversationContext.Scope;
        var overdueAction = overdueOnly ? AssistantQueryOverdueAction.SET
            : isFollowUp ? AssistantQueryOverdueAction.PRESERVE : AssistantQueryOverdueAction.SET;
        var activityAction = calls || visits ? AssistantQueryActivityAction.SET
            : isFollowUp ? AssistantQueryActivityAction.PRESERVE : AssistantQueryActivityAction.SET;
        var customerFilterAction = AssistantQueryCustomerFilterAction.NONE;
        var filterName = intent == AssistantQueryIntent.CUSTOMER_LAST_CALL ? null : ExtractCustomerFilterName(text);
        if (filterName is not null && AssistantQueryDateRangeResolver.HasTemporalCue(Normalize(filterName)))
            filterName = null;
        if (filterName is not null)
        {
            customerFilterAction = AssistantQueryCustomerFilterAction.SET_NAME;
            customerName = filterName;
        }
        else if (isFollowUp && conversationContext?.CustomerFilterId is not null)
            customerFilterAction = AssistantQueryCustomerFilterAction.PRESERVE;
        else if (ContainsAny(current, "without customer", "all customers", "todos los clientes"))
            customerFilterAction = AssistantQueryCustomerFilterAction.CLEAR;

        return Task.FromResult(new AssistantQueryInterpretation(intent, scope, days, customerName, overdueOnly, activityType, referenceOrdinal,
            Continuity: isFollowUp ? AssistantQueryContinuity.REFINEMENT : AssistantQueryContinuity.NEW_QUERY,
            ScopeAction: scopeAction, OverdueAction: overdueAction, ActivityAction: activityAction,
            CustomerFilterAction: customerFilterAction, Temporal: temporal, ResultLimit: latestCallAcrossCustomers ? 1 : null,
            SortOrder: latestCallAcrossCustomers ? AssistantQuerySortOrder.DESC : null));
    }

    private static AssistantQueryTemporalIntent? ParseTemporal(string normalized, string original,
        AssistantQueryConversationContext? context, bool isFollowUp)
    {
        var number = @"(?<count>\d{1,4}|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|quince|veinte|treinta|sesenta|noventa|uno|una|dos|tres|cuatro|cinco|seis|siete|ocho|nueve|diez|once|doce)";
        var unitPattern = @"(?<unit>days?|weeks?|months?|quarters?|years?|dias?|semanas?|mes(?:es)?|trimestres?|anos?)";
        var modification = Regex.Match(normalized, $@"\b(?<operation>expand|increase|amplia|amplie|aumenta|shrink|reduce|limita|narrow|shift|move|desplaza|mueve)\b.*?{number}\s+{unitPattern}\b", RegexOptions.CultureInvariant);
        if (modification.Success && context is not null && TryNumber(modification.Groups["count"].Value, out var modifiedAmount) && TryUnit(modification.Groups["unit"].Value, out var modifiedUnit))
        {
            var operationText = modification.Groups["operation"].Value;
            var operation = ContainsAny(operationText, "expand", "increase", "amplia", "amplie", "aumenta")
                ? AssistantQueryTemporalOperation.EXPAND
                : ContainsAny(operationText, "shrink", "reduce", "limita", "narrow")
                    ? AssistantQueryTemporalOperation.SHRINK : AssistantQueryTemporalOperation.SHIFT;
            var direction = ContainsAny(normalized, "back", "backward", "ago", "hacia atras")
                ? AssistantQueryTemporalDirection.PAST
                : context.RangeDirection == AssistantQueryTemporalDirection.PAST
                    ? AssistantQueryTemporalDirection.PAST : AssistantQueryTemporalDirection.FUTURE;
            return new(AssistantQueryTemporalKind.MODIFY_PREVIOUS, direction, modifiedUnit, modifiedAmount,
                Operation: operation, Edge: operation == AssistantQueryTemporalOperation.SHIFT ? AssistantQueryTemporalEdge.BOTH : null);
        }

        var rolling = Regex.Match(normalized, $@"\b(?<direction>last|past|previous|next|upcoming|ultimos?|ultimas?|proximos?|proximas?|siguientes?)\s+{number}\s+{unitPattern}\b", RegexOptions.CultureInvariant);
        if (rolling.Success && TryNumber(rolling.Groups["count"].Value, out var amount) && TryUnit(rolling.Groups["unit"].Value, out var unit))
        {
            var direction = ContainsAny(rolling.Groups["direction"].Value, "next", "upcoming", "proxim")
                ? AssistantQueryTemporalDirection.FUTURE : AssistantQueryTemporalDirection.PAST;
            return new(AssistantQueryTemporalKind.ROLLING_WINDOW, direction, unit, amount);
        }

        var calendar = Regex.Match(normalized,
            @"\b(?<direction>this|current|next|last|previous|esta|este|actual|proxima|proximo|siguiente|pasada|pasado|anterior)\s+(?<unit>week|semana|month|mes|quarter|trimestre|year|ano)\b|\b(?<unit2>week|semana|month|mes|quarter|trimestre|year|ano)\s+(?<direction2>que viene|pasado|pasada|anterior|siguiente)\b",
            RegexOptions.CultureInvariant);
        if (calendar.Success)
        {
            var unitText = calendar.Groups["unit"].Success ? calendar.Groups["unit"].Value : calendar.Groups["unit2"].Value;
            var directionText = calendar.Groups["direction"].Success ? calendar.Groups["direction"].Value : calendar.Groups["direction2"].Value;
            if (TryUnit(unitText, out var calendarUnit))
            {
                var direction = ContainsAny(directionText, "next", "proxim", "siguiente", "que viene") ? AssistantQueryTemporalDirection.NEXT
                    : ContainsAny(directionText, "last", "previous", "pasad", "anterior") ? AssistantQueryTemporalDirection.PREVIOUS
                    : AssistantQueryTemporalDirection.CURRENT;
                return new(AssistantQueryTemporalKind.CALENDAR_PERIOD, direction, calendarUnit, 1);
            }
        }

        var explicitDates = Regex.Matches(original, @"\b\d{4}-\d{2}-\d{2}\b").Select(match =>
            DateOnly.TryParseExact(match.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : (DateOnly?)null)
            .Where(date => date is not null).Select(date => date!.Value).Take(2).ToArray();
        if (explicitDates.Length > 0)
            return new(AssistantQueryTemporalKind.ABSOLUTE_RANGE, FromDate: explicitDates[0], ToDate: explicitDates.Length > 1 ? explicitDates[1] : explicitDates[0]);

        var relative = Regex.Match(normalized, $@"\b(?:in|within|en|dentro de|hace)\s+{number}\s+{unitPattern}\b", RegexOptions.CultureInvariant);
        var isAgo = false;
        if (!relative.Success)
        {
            relative = Regex.Match(normalized, $@"\b{number}\s+{unitPattern}\s+ago\b", RegexOptions.CultureInvariant);
            isAgo = relative.Success;
        }
        if (relative.Success && TryNumber(relative.Groups["count"].Value, out var pointAmount) &&
            TryUnit(relative.Groups["unit"].Value, out var pointUnit))
        {
            var past = isAgo || ContainsAny(relative.Value, "hace");
            return new(AssistantQueryTemporalKind.RELATIVE_POINT, past ? AssistantQueryTemporalDirection.PAST : AssistantQueryTemporalDirection.FUTURE, pointUnit, pointAmount);
        }
        // Leave unmatched date wording to the legacy resolver, including unresolved cues.
        return AssistantQueryDateRangeResolver.HasTemporalCue(original) ? null : new(AssistantQueryTemporalKind.NONE);
    }

    private static string? ExtractCustomerFilterName(string original)
    {
        var match = Regex.Match(original,
            @"\b(?:de|for|of|para)\s+(?<name>[\p{L}\p{N}][\p{L}\p{N} .&'-]{0,98}?)(?=\s+(?:this|next|last|past|upcoming|esta|este|proxima|proximo|pasada|pasado|siguiente)\s+(?:week|semana|month|mes|quarter|trimestre|year|ano)\b|[?.!]*$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success) return null;
        var offset = match.Groups["name"].Index;
        var value = original[offset..].Trim().TrimEnd('?', '.', '!', ' ');
        return value.Length is > 0 and <= 100 ? value : null;
    }

    private static bool TryNumber(string value, out int number) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number) ||
        NumberWords.TryGetValue(value, out number);

    private static bool TryUnit(string value, out AssistantQueryTemporalUnit unit)
    {
        var parsed = Normalize(value) switch
        {
            "day" or "days" or "dia" or "dias" => (AssistantQueryTemporalUnit?)AssistantQueryTemporalUnit.DAY,
            "week" or "weeks" or "semana" or "semanas" => AssistantQueryTemporalUnit.WEEK,
            "month" or "months" or "mes" or "meses" => AssistantQueryTemporalUnit.MONTH,
            "quarter" or "quarters" or "trimestre" or "trimestres" => AssistantQueryTemporalUnit.QUARTER,
            "year" or "years" or "ano" or "anos" => AssistantQueryTemporalUnit.YEAR,
            _ => null
        };
        unit = parsed ?? default;
        return parsed is not null;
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
