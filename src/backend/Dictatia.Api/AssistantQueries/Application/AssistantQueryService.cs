using Dictatia.Api.Activities.Application;
using Dictatia.Api.Activities.Domain;
using Dictatia.Api.Commitments.Application;
using Dictatia.Api.Commitments.Domain;
using Dictatia.Api.Customers.Application;
using Dictatia.Api.Customers.Domain;
using System.Diagnostics;
using System.Globalization;

namespace Dictatia.Api.AssistantQueries.Application;

public sealed class AssistantQueryService(
    IAssistantQueryIntentInterpreter interpreter,
    CommitmentService commitments,
    ActivityQueryService activities,
    CustomerQueryService customers,
    CustomerService customerService,
    TimeProvider timeProvider,
    ILogger<AssistantQueryService> logger)
{
    private const int MaximumItems = 25;
    private const int CustomerPageSize = 100;
    private const int MaximumCustomersScanned = 1_000;
    private const int MaximumLookbackDays = 3_660;
    private static readonly HashSet<string> GenericCustomerNameTokens = new(StringComparer.Ordinal)
    {
        "CLIENT", "CLIENTE", "CUSTOMER", "DEMO", "S", "L", "A", "SL", "SLU", "SA", "SAU", "SAS", "SRL", "SRO", "LLC", "LTD", "LIMITED", "INC", "CORP", "CORPORATION", "COMPANY", "THE", "DE", "DEL", "LA", "EL", "Y", "AND"
    };
    private sealed record CustomerCandidateResolution(CustomerListItem? Selected, IReadOnlyList<CustomerListItem> Candidates);
    private static readonly HashSet<string> CapabilityQuestionPhrases = new(StringComparer.Ordinal)
    {
        "WHAT CAN I ASK", "WHAT CAN I ASK ABOUT", "WHAT CAN I ASK YOU", "WHAT CAN I ASK YOU ABOUT",
        "WHAT QUESTIONS CAN I ASK", "WHAT QUESTIONS CAN I ASK YOU", "WHAT CAN YOU DO", "WHAT ARE YOU ABLE TO DO",
        "QUE PUEDO PREGUNTAR", "QUE PUEDO PREGUNTARTE", "QUE PREGUNTAS PUEDO HACER", "QUE PREGUNTAS PUEDO HACERTE",
        "QUE PUEDES HACER", "PARA QUE SIRVES"
    };

    public async Task<AssistantQueryAnswer> QueryAsync(
        string queryText,
        AssistantQueryActor actor,
        string? timeZoneId,
        string? transcribedQueryText,
        CancellationToken cancellationToken,
        AssistantQueryConversationContext? conversationContext = null,
        string? correlationId = null)
    {
        correlationId ??= "unavailable";
        var startedAt = Stopwatch.GetTimestamp();
        var timeZone = ResolveTimeZone(timeZoneId);
        var boundedContext = ValidateConversationContext(conversationContext);

        var phaseStartedAt = Stopwatch.GetTimestamp();
        var interpretation = IsCapabilityDiscoveryQuestion(queryText)
            ? new AssistantQueryInterpretation(AssistantQueryIntent.CAPABILITY_DISCOVERY, AssistantQueryScope.TEAM)
            : await interpreter.InterpretAsync(queryText, boundedContext, correlationId, cancellationToken);
        logger.LogInformation("Assistant phase completed. CorrelationId={CorrelationId} Phase=interpretation_validation Status=received DurationMs={DurationMs}",
            correlationId, Stopwatch.GetElapsedTime(phaseStartedAt).TotalMilliseconds);
        if (!IsValidInterpretation(interpretation))
        {
            logger.LogWarning("Assistant interpretation rejected. CorrelationId={CorrelationId} Phase=intention_validation ProblemCode=invalid_intent_response DurationMs={DurationMs}",
                correlationId, Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
            return PreserveContext(Clarification(AssistantQueryIntent.UNSUPPORTED, "INVALID_INTENT_RESPONSE",
                "I could not safely interpret that question. Please rephrase it as a supported CRM question.", transcribedQueryText), boundedContext);
        }
        logger.LogInformation("Assistant phase completed. CorrelationId={CorrelationId} Phase=intention_validation Status=valid DurationMs={DurationMs}",
            correlationId, Stopwatch.GetElapsedTime(phaseStartedAt).TotalMilliseconds);

        if (interpretation.Intent == AssistantQueryIntent.CAPABILITY_DISCOVERY)
        {
            logger.LogInformation("Assistant capability discovery completed. CorrelationId={CorrelationId} Phase=finalization HttpStatus=200 DurationMs={DurationMs}",
                correlationId, Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
            return new AssistantQueryAnswer("ANSWER", "CAPABILITY_DISCOVERY", null,
                "Capability information is available in the localized interface.", timeProvider.GetUtcNow().UtcDateTime,
                [], 0, false, null, null, boundedContext);
        }

        if (interpretation.Continuity == AssistantQueryContinuity.AMBIGUOUS)
            return PreserveContext(Clarification(AssistantQueryIntent.AMBIGUOUS, "AMBIGUOUS_INTENT",
                "Please clarify whether you are starting a new CRM question or refining the previous one.", transcribedQueryText), boundedContext);

        var isRefinement = interpretation.Continuity == AssistantQueryContinuity.REFINEMENT && boundedContext is not null;
        var intent = isRefinement && interpretation.Intent == AssistantQueryIntent.AMBIGUOUS
            ? boundedContext!.Intent
            : interpretation.Intent;
        if (intent is AssistantQueryIntent.AMBIGUOUS or AssistantQueryIntent.UNSUPPORTED)
            return PreserveContext(Clarification(AssistantQueryIntent.UNSUPPORTED, "UNSUPPORTED_INTENT",
                "I cannot answer that CRM question. Rephrase it as a supported CRM query.", transcribedQueryText), boundedContext);

        var scope = isRefinement && interpretation.ScopeAction == AssistantQueryScopeAction.PRESERVE
            ? boundedContext!.Scope
            : interpretation.Scope;
        if (actor.IsIntegration && scope == AssistantQueryScope.PERSONAL)
            throw new AssistantQueryAuthorizationException();
        RequireIntentPermissions(actor, intent);
        var overdueOnly = intent == AssistantQueryIntent.PENDING_COMMITMENTS && isRefinement &&
            interpretation.OverdueAction == AssistantQueryOverdueAction.PRESERVE
                ? boundedContext!.OverdueOnly
                : interpretation.OverdueOnly;
        var activityType = isRefinement && interpretation.ActivityAction == AssistantQueryActivityAction.PRESERVE
            ? boundedContext!.ActivityType
            : interpretation.ActivityType;

        var contextStartedAt = Stopwatch.GetTimestamp();
        Guid? customerFilterId = null;
        var customerAction = interpretation.CustomerFilterAction;
        if ((customerAction is AssistantQueryCustomerFilterAction.SET_NAME or AssistantQueryCustomerFilterAction.SET_REFERENCE) &&
            intent is not (AssistantQueryIntent.PENDING_COMMITMENTS or AssistantQueryIntent.UPCOMING_ACTIVITIES))
            return PreserveContext(Clarification(AssistantQueryIntent.UNSUPPORTED, "UNSUPPORTED_INTENT",
                "A Customer filter is not supported for that query. Ask about commitments or scheduled Activities for a Customer.", transcribedQueryText), boundedContext);
        if (isRefinement && customerAction is AssistantQueryCustomerFilterAction.PRESERVE or AssistantQueryCustomerFilterAction.NONE)
            customerFilterId = boundedContext!.CustomerFilterId;
        else if (isRefinement && customerAction == AssistantQueryCustomerFilterAction.SET_REFERENCE)
        {
            var selectedReference = boundedContext!.CustomerReferences.SingleOrDefault(item => item.Ordinal == interpretation.CustomerReferenceOrdinal);
            if (selectedReference is null)
                return PreserveContext(Clarification(AssistantQueryIntent.UNSUPPORTED, "AMBIGUOUS_CUSTOMER",
                    "I cannot safely identify that Customer from the previous result. Please name the Customer again.", transcribedQueryText), boundedContext);
            customerFilterId = selectedReference.CustomerId;
        }
        else if (customerAction == AssistantQueryCustomerFilterAction.SET_NAME)
        {
            if (actor.IsIntegration) RequirePermissions(actor, "customers.read");
            if (string.IsNullOrWhiteSpace(interpretation.CustomerName))
                return PreserveContext(Clarification(AssistantQueryIntent.UNSUPPORTED, "AMBIGUOUS_CUSTOMER",
                    "Please name the Customer you want to filter by.", transcribedQueryText), boundedContext);
            var resolution = await FindCustomerCandidatesAsync(interpretation.CustomerName, cancellationToken);
            if (resolution.Selected is null)
            {
                var items = resolution.Candidates.Take(5).Select(item => new AssistantQueryItem(
                    "CUSTOMER", item.Id,
                    string.IsNullOrWhiteSpace(item.TradeName) ? item.LegalName : $"{item.LegalName} ({item.TradeName})",
                    null, null, null, item.IsActive ? "ACTIVE" : "INACTIVE", $"/customers/{item.Id:D}")).ToArray();
                var clarificationContext = items.Length == 0
                    ? boundedContext
                    : CreateCustomerResolutionContext(intent, scope,
                        ResolveTemporalIntent(queryText, interpretation with { Intent = intent, Scope = scope, OverdueOnly = overdueOnly, ActivityType = activityType },
                            boundedContext, isRefinement, timeZone, timeProvider.GetUtcNow().UtcDateTime).Range,
                        activityType, interpretation with { Intent = intent, Scope = scope, OverdueOnly = overdueOnly, ActivityType = activityType },
                        items.Select(item => item.RecordId).ToArray());
                return new AssistantQueryAnswer("CLARIFICATION", intent.ToString(), scope,
                    items.Length > 0 ? "Select a relevant Customer to continue your original question." : "I could not find that Customer. Check the legal or trade name and try again.",
                    timeProvider.GetUtcNow().UtcDateTime, items, resolution.Candidates.Count, resolution.Candidates.Count > items.Length, "AMBIGUOUS_CUSTOMER", transcribedQueryText,
                    clarificationContext);
            }
            customerFilterId = resolution.Selected.Id;
        }
        else if (customerAction == AssistantQueryCustomerFilterAction.CLEAR)
            customerFilterId = null;
        else if (customerAction == AssistantQueryCustomerFilterAction.SET_REFERENCE)
            return PreserveContext(Clarification(AssistantQueryIntent.UNSUPPORTED, "AMBIGUOUS_CUSTOMER",
                "I cannot safely identify that Customer from the current query. Please name the Customer again.", transcribedQueryText), boundedContext);

        if (customerFilterId is not null && intent is not (AssistantQueryIntent.PENDING_COMMITMENTS or AssistantQueryIntent.UPCOMING_ACTIVITIES))
            return PreserveContext(Clarification(AssistantQueryIntent.UNSUPPORTED, "UNSUPPORTED_INTENT",
                "A Customer filter is not supported for that query. Ask about commitments or scheduled Activities for a Customer.", transcribedQueryText), boundedContext);

        if (actor.IsIntegration && customerFilterId is not null)
            RequirePermissions(actor, "customers.read");
        if (customerFilterId is { } requestedCustomerId &&
            await customerService.GetAsync(requestedCustomerId, cancellationToken) is null)
            return PreserveContext(Clarification(AssistantQueryIntent.UNSUPPORTED, "AMBIGUOUS_CUSTOMER",
                "That Customer is no longer available. Please search for the Customer again.", transcribedQueryText), boundedContext);

        var effectiveInterpretation = interpretation with
        {
            Intent = intent,
            Scope = scope,
            OverdueOnly = overdueOnly,
            ActivityType = activityType,
            ResolvedCustomerId = customerFilterId
        };

        if (overdueOnly && intent != AssistantQueryIntent.PENDING_COMMITMENTS)
            return PreserveContext(Clarification(AssistantQueryIntent.UNSUPPORTED, "UNSUPPORTED_INTENT",
                "The overdue-only filter is supported for commitments. Ask for commitments to use it.", transcribedQueryText), boundedContext);
        if (activityType is not null && intent is not (AssistantQueryIntent.UPCOMING_ACTIVITIES or AssistantQueryIntent.RECENT_VISITS or AssistantQueryIntent.RECENT_CALLS))
            return PreserveContext(Clarification(AssistantQueryIntent.UNSUPPORTED, "UNSUPPORTED_INTENT",
                "Activity-type filtering is not supported for that query.", transcribedQueryText), boundedContext);

        Customer? referencedCustomer = null;
        if (interpretation.CustomerReferenceOrdinal is { } ordinal &&
            intent is AssistantQueryIntent.CUSTOMER_LAST_VISIT or AssistantQueryIntent.CUSTOMER_LAST_CALL)
        {
            var reference = boundedContext?.CustomerReferences.SingleOrDefault(item => item.Ordinal == ordinal);
            if (reference is null)
                return PreserveContext(Clarification(AssistantQueryIntent.UNSUPPORTED, "AMBIGUOUS_CUSTOMER",
                    "I cannot safely identify that Customer from the previous result. Please name the Customer again.", transcribedQueryText), boundedContext);
            referencedCustomer = await customerService.GetAsync(reference.CustomerId, cancellationToken);
            if (referencedCustomer is null)
                return PreserveContext(Clarification(AssistantQueryIntent.UNSUPPORTED, "AMBIGUOUS_CUSTOMER",
                    "That Customer is no longer available. Please search for the Customer again.", transcribedQueryText), boundedContext);
            effectiveInterpretation = effectiveInterpretation with { CustomerName = referencedCustomer.LegalName };
        }

        logger.LogInformation("Assistant phase completed. CorrelationId={CorrelationId} Phase=context_resolution Status=resolved Intent={Intent} Scope={Scope} HasCustomerFilter={HasCustomerFilter} OverdueOnly={OverdueOnly} DurationMs={DurationMs}",
            correlationId, intent, scope, customerFilterId is not null, overdueOnly, Stopwatch.GetElapsedTime(contextStartedAt).TotalMilliseconds);

        var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
        var temporalStartedAt = Stopwatch.GetTimestamp();
        var dateRange = ResolveTemporalIntent(queryText, effectiveInterpretation, boundedContext, isRefinement, timeZone, nowUtc);
        logger.LogInformation("Assistant phase completed. CorrelationId={CorrelationId} Phase=temporal_resolution Status={Status} HasRange={HasRange} DurationMs={DurationMs}",
            correlationId, dateRange.State, dateRange.Range is not null, Stopwatch.GetElapsedTime(temporalStartedAt).TotalMilliseconds);
        if (dateRange.State == AssistantQueryDateRangeState.Unresolved)
            return PreserveContext(Clarification(AssistantQueryIntent.UNSUPPORTED, "TEMPORAL_REFERENCE_UNRESOLVED",
                "I could not resolve the requested date period safely. Please specify an exact date or a clear period such as this week, next month, or the last 30 days.",
                transcribedQueryText), boundedContext);

        phaseStartedAt = Stopwatch.GetTimestamp();
        var answer = intent switch
        {
            AssistantQueryIntent.PENDING_COMMITMENTS => await PendingCommitmentsAsync(effectiveInterpretation, dateRange.Range, actor, timeZone, nowUtc, transcribedQueryText, cancellationToken),
            AssistantQueryIntent.RECENT_VISITS => await RecentVisitsAsync(effectiveInterpretation, dateRange.Range, ActivityType.VISIT, actor, timeZone, nowUtc, transcribedQueryText, cancellationToken),
            AssistantQueryIntent.RECENT_CALLS => await RecentVisitsAsync(effectiveInterpretation, dateRange.Range, ActivityType.CALL, actor, timeZone, nowUtc, transcribedQueryText, cancellationToken),
            AssistantQueryIntent.UPCOMING_ACTIVITIES => await UpcomingActivitiesAsync(effectiveInterpretation, dateRange.Range, actor, timeZone, nowUtc, transcribedQueryText, cancellationToken),
            AssistantQueryIntent.CUSTOMER_LAST_VISIT => await CustomerLastActivityAsync(effectiveInterpretation, dateRange.Range, ActivityType.VISIT, referencedCustomer, actor, timeZone, nowUtc, transcribedQueryText, cancellationToken),
            AssistantQueryIntent.CUSTOMER_LAST_CALL => await CustomerLastActivityAsync(effectiveInterpretation, dateRange.Range, ActivityType.CALL, referencedCustomer, actor, timeZone, nowUtc, transcribedQueryText, cancellationToken),
            AssistantQueryIntent.CUSTOMER_ACTIVITY_GAPS => await CustomerActivityGapsAsync(effectiveInterpretation, dateRange.Range, actor, timeZone, nowUtc, transcribedQueryText, cancellationToken),
            AssistantQueryIntent.RECORD_INSTRUCTION => new AssistantQueryAnswer("PROPOSAL_REQUIRED", "RECORD_INSTRUCTION", effectiveInterpretation.Scope,
                "I did not create a draft or change CRM data. Use Private Notes to create or review a proposal, then confirm it explicitly.",
                nowUtc, [], 0, false, "RECORD_REVIEW_REQUIRED", transcribedQueryText),
            _ => Clarification(AssistantQueryIntent.UNSUPPORTED, "UNSUPPORTED_INTENT",
                "I cannot answer that CRM question. Rephrase it as a supported CRM query.", transcribedQueryText)
        };
        logger.LogInformation("Assistant phase completed. CorrelationId={CorrelationId} Phase=query_execution Status=success ResultCount={ResultCount} DurationMs={DurationMs}",
            correlationId, answer.Total, Stopwatch.GetElapsedTime(phaseStartedAt).TotalMilliseconds);

        if (answer.Status != "ANSWER") return PreserveContext(answer, boundedContext);
        var effectiveRange = GetEffectiveRange(intent, dateRange.Range, overdueOnly, timeZone, nowUtc);
        var appliedPeriod = GetAppliedPeriod(intent, dateRange.AppliedPeriod, effectiveRange, overdueOnly, timeZone, nowUtc);
        var finalized = answer with { AppliedPeriod = appliedPeriod };
        var nextContext = BuildConversationContext(finalized, effectiveInterpretation, effectiveRange, customerFilterId, appliedPeriod);
        logger.LogInformation("Assistant query completed. CorrelationId={CorrelationId} Phase=finalization Status=ANSWER HttpStatus=200 DurationMs={DurationMs}",
            correlationId, Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
        return finalized with { ConversationContext = nextContext };
    }
    public static AssistantQueryConversationContext? ValidateConversationContext(AssistantQueryConversationContext? context)
    {
        if (context is null) return null;
        if (!Enum.IsDefined(context.Intent) || context.Intent is AssistantQueryIntent.RECORD_INSTRUCTION or AssistantQueryIntent.UNSUPPORTED or AssistantQueryIntent.AMBIGUOUS || !Enum.IsDefined(context.Scope) ||
            !Enum.IsDefined(context.RangeKind) || context.RangeDirection is { } rangeDirection && !Enum.IsDefined(rangeDirection) ||
            context.RangeUnit is { } rangeUnit && !Enum.IsDefined(rangeUnit) || context.RangeAmount is < 1 or > MaximumLookbackDays ||
            context.CustomerFilterId == Guid.Empty || context.OverdueOnly && context.Intent != AssistantQueryIntent.PENDING_COMMITMENTS ||
            context.ActivityType is { } activityType && !Enum.IsDefined(activityType) ||
            context.CustomerReferences is null || context.CustomerReferences.Count > 10 ||
            context.CustomerReferences.Any(reference => reference is null || reference.Ordinal is < 1 or > 10 || reference.CustomerId == Guid.Empty) ||
            context.CustomerReferences.Select(reference => reference.Ordinal).Distinct().Count() != context.CustomerReferences.Count ||
            context.CustomerReferences.Select(reference => reference.CustomerId).Distinct().Count() != context.CustomerReferences.Count ||
            context.FromDate is { } from && context.ToDate is { } to && (from > to || to.DayNumber - from.DayNumber > MaximumLookbackDays))
            throw new AssistantQueryValidationException("conversationContext", "conversationContext contains invalid or excessive semantic state.");

        return context with { CustomerReferences = context.CustomerReferences.OrderBy(reference => reference.Ordinal).ToArray() };
    }

    private static bool IsCapabilityDiscoveryQuestion(string queryText)
    {
        var normalized = CustomerNormalization.NormalizeSearchValue(queryText);
        if (string.IsNullOrWhiteSpace(normalized)) return false;
        var words = normalized.Split([' ', '?', '¿', '!', '¡', '.', ',', ';', ':'], StringSplitOptions.RemoveEmptyEntries);
        return CapabilityQuestionPhrases.Contains(string.Join(' ', words));
    }

    private static bool IsValidInterpretation(AssistantQueryInterpretation interpretation) =>
        Enum.IsDefined(interpretation.Intent) && Enum.IsDefined(interpretation.Scope) &&
        Enum.IsDefined(interpretation.Continuity) && Enum.IsDefined(interpretation.ScopeAction) &&
        Enum.IsDefined(interpretation.OverdueAction) && Enum.IsDefined(interpretation.ActivityAction) &&
        Enum.IsDefined(interpretation.CustomerFilterAction) &&
        interpretation.LookbackDays is null or (>= 1 and <= MaximumLookbackDays) &&
        interpretation.CustomerName is null or { Length: > 0 and <= 100 } &&
        (interpretation.ActivityType is null || Enum.IsDefined(interpretation.ActivityType.Value)) &&
        interpretation.CustomerReferenceOrdinal is null or (>= 1 and <= 10) &&
        (interpretation.CustomerName is null || (interpretation.Intent is AssistantQueryIntent.CUSTOMER_LAST_VISIT or AssistantQueryIntent.CUSTOMER_LAST_CALL) || interpretation.CustomerFilterAction == AssistantQueryCustomerFilterAction.SET_NAME) &&
        (interpretation.CustomerFilterAction != AssistantQueryCustomerFilterAction.SET_NAME || !string.IsNullOrWhiteSpace(interpretation.CustomerName)) &&
        (interpretation.CustomerFilterAction != AssistantQueryCustomerFilterAction.SET_REFERENCE || interpretation.CustomerReferenceOrdinal is not null) &&
        (interpretation.CustomerReferenceOrdinal is null || (interpretation.Intent is AssistantQueryIntent.CUSTOMER_LAST_VISIT or AssistantQueryIntent.CUSTOMER_LAST_CALL) || interpretation.CustomerFilterAction == AssistantQueryCustomerFilterAction.SET_REFERENCE) &&
        (interpretation.Temporal is null || IsValidTemporalIntent(interpretation.Temporal));

    private static bool IsValidTemporalIntent(AssistantQueryTemporalIntent temporal)
    {
        if (!Enum.IsDefined(temporal.Kind) ||
            temporal.Direction is { } direction && !Enum.IsDefined(direction) ||
            temporal.Unit is { } unit && !Enum.IsDefined(unit) ||
            temporal.Operation is { } operation && !Enum.IsDefined(operation) ||
            temporal.Edge is { } edge && !Enum.IsDefined(edge) ||
            temporal.Amount is < 1 or > MaximumLookbackDays ||
            temporal.FromDate is { } from && from.Year is < 1900 or > 9998 ||
            temporal.ToDate is { } to && to.Year is < 1900 or > 9998 ||
            temporal.FromDate is { } rangeStart && temporal.ToDate is { } rangeEnd && rangeStart > rangeEnd)
            return false;

        var noRange = temporal.FromDate is null && temporal.ToDate is null;
        var noRangeMath = temporal.Direction is null && temporal.Unit is null && temporal.Amount is null &&
            temporal.Operation is null && temporal.Edge is null;
        return temporal.Kind switch
        {
            AssistantQueryTemporalKind.NONE or AssistantQueryTemporalKind.AMBIGUOUS => noRange && noRangeMath,
            AssistantQueryTemporalKind.CALENDAR_PERIOD => noRange && temporal.Unit is not null &&
                (temporal.Direction is AssistantQueryTemporalDirection.CURRENT or AssistantQueryTemporalDirection.PREVIOUS or AssistantQueryTemporalDirection.NEXT) &&
                (temporal.Amount is null or 1) && temporal.Operation is null && temporal.Edge is null,
            AssistantQueryTemporalKind.ROLLING_WINDOW or AssistantQueryTemporalKind.RELATIVE_POINT => noRange &&
                (temporal.Direction is AssistantQueryTemporalDirection.PAST or AssistantQueryTemporalDirection.FUTURE) &&
                temporal.Unit is not null && temporal.Amount is not null && temporal.Operation is null && temporal.Edge is null,
            AssistantQueryTemporalKind.ABSOLUTE_RANGE => !noRange && noRangeMath,
            AssistantQueryTemporalKind.MODIFY_PREVIOUS => noRange &&
                (temporal.Direction is AssistantQueryTemporalDirection.PAST or AssistantQueryTemporalDirection.FUTURE) &&
                temporal.Unit is not null && temporal.Amount is not null && temporal.Operation is not null,
            _ => false
        };
    }

    private static AssistantQueryAnswer PreserveContext(AssistantQueryAnswer answer, AssistantQueryConversationContext? context) =>
        answer with { ConversationContext = context };

    private async Task<CustomerCandidateResolution> FindCustomerCandidatesAsync(string requestedName, CancellationToken cancellationToken)
    {
        var search = await customers.ListAsync(new CustomerListQuery(null, null, null, null, requestedName.Trim(), null, null,
            false, "relevance", false, 1, 20), cancellationToken);
        if (search.Items.Count == 0 && requestedName.Any(char.IsDigit))
        {
            search = await customers.ListAsync(new CustomerListQuery(null, null, null, null, null, requestedName.Trim(), null,
                false, "relevance", false, 1, 20), cancellationToken);
        }
        return RankCustomerCandidates(search.Items, requestedName, search.Total);
    }

    private static CustomerCandidateResolution RankCustomerCandidates(
        IReadOnlyList<CustomerListItem> items,
        string requestedName,
        int total)
    {
        var normalizedName = CustomerNormalization.NormalizeSearchValue(requestedName);
        var exactMatches = items.Where(item =>
                string.Equals(CustomerNormalization.NormalizeSearchValue(item.LegalName), normalizedName, StringComparison.Ordinal) ||
                string.Equals(CustomerNormalization.NormalizeSearchValue(item.TradeName), normalizedName, StringComparison.Ordinal) ||
                item.TaxIdentifier is not null && string.Equals(
                    CustomerNormalization.NormalizeTaxIdentifier(item.TaxIdentifier, item.TaxCountryCode),
                    CustomerNormalization.NormalizeTaxIdentifier(requestedName, item.TaxCountryCode), StringComparison.Ordinal))
            .DistinctBy(item => item.Id).ToArray();
        if (exactMatches.Length == 1) return new(exactMatches[0], exactMatches);
        if (exactMatches.Length > 1) return new(null, exactMatches);

        var requestedTokens = CustomerNameTokens(requestedName);
        if (requestedTokens.Length == 0) return new(null, []);
        var ranked = items.Select(item =>
        {
            var candidateTokens = CustomerNameTokens($"{item.LegalName} {item.TradeName}");
            var exactTokenMatches = 0;
            var approximateTokenMatches = 0;
            foreach (var requestedToken in requestedTokens)
            {
                if (candidateTokens.Contains(requestedToken, StringComparer.Ordinal)) exactTokenMatches++;
                else if (candidateTokens.Any(candidateToken => IsOneCharacterApart(requestedToken, candidateToken))) approximateTokenMatches++;
            }
            return (Item: item, Exact: exactTokenMatches, Approximate: approximateTokenMatches,
                Matched: exactTokenMatches + approximateTokenMatches);
        })
        .Where(candidate => candidate.Matched > 0)
        .OrderByDescending(candidate => candidate.Matched)
        .ThenByDescending(candidate => candidate.Exact)
        .ThenBy(candidate => candidate.Item.LegalName, StringComparer.Ordinal)
        .ThenBy(candidate => candidate.Item.Id)
        .ToArray();

        var completeMatches = ranked.Where(candidate => candidate.Matched == requestedTokens.Length).ToArray();
        if (completeMatches.Length == 1 && total <= items.Count)
            return new(completeMatches[0].Item, [completeMatches[0].Item]);

        var candidates = completeMatches.Length > 0 ? completeMatches : ranked;
        return new(null, candidates.Select(candidate => candidate.Item).ToArray());
    }

    private static string[] CustomerNameTokens(string? value)
    {
        var normalized = CustomerNormalization.NormalizeSearchValue(value);
        if (string.IsNullOrWhiteSpace(normalized)) return [];
        return normalized.Split([' ', '.', ',', ';', ':', '-', '/', '\\', '(', ')', '[', ']', '\'', '"'], StringSplitOptions.RemoveEmptyEntries)
            .Where(token => token.Any(char.IsLetterOrDigit) && !GenericCustomerNameTokens.Contains(token))
            .Select(token => token.All(char.IsDigit) && long.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                ? number.ToString(CultureInfo.InvariantCulture)
                : token)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    private static bool IsOneCharacterApart(string left, string right)
    {
        if (left.Length < 4 || right.Length < 4 || Math.Abs(left.Length - right.Length) > 1) return false;
        var leftIndex = 0;
        var rightIndex = 0;
        var differences = 0;
        while (leftIndex < left.Length && rightIndex < right.Length)
        {
            if (left[leftIndex] == right[rightIndex])
            {
                leftIndex++;
                rightIndex++;
                continue;
            }
            if (++differences > 1) return false;
            if (left.Length > right.Length) leftIndex++;
            else if (right.Length > left.Length) rightIndex++;
            else { leftIndex++; rightIndex++; }
        }
        return differences + (left.Length - leftIndex) + (right.Length - rightIndex) <= 1;
    }

    private static AssistantQueryConversationContext CreateCustomerResolutionContext(
        AssistantQueryIntent intent,
        AssistantQueryScope scope,
        AssistantQueryDateRange? dateRange,
        AssistantQueryActivityType? activityType,
        AssistantQueryInterpretation interpretation,
        IReadOnlyList<Guid> customerIds)
    {
        var temporal = interpretation.Temporal;
        var rangeKind = temporal?.Kind switch
        {
            AssistantQueryTemporalKind.CALENDAR_PERIOD => AssistantQueryRangeKind.CALENDAR_PERIOD,
            AssistantQueryTemporalKind.ROLLING_WINDOW => AssistantQueryRangeKind.ROLLING_WINDOW,
            AssistantQueryTemporalKind.ABSOLUTE_RANGE => AssistantQueryRangeKind.ABSOLUTE_RANGE,
            AssistantQueryTemporalKind.RELATIVE_POINT => AssistantQueryRangeKind.RELATIVE_POINT,
            AssistantQueryTemporalKind.MODIFY_PREVIOUS => AssistantQueryRangeKind.MODIFIED_RANGE,
            _ => dateRange is null ? AssistantQueryRangeKind.NONE : AssistantQueryRangeKind.ABSOLUTE_RANGE
        };
        return new AssistantQueryConversationContext(intent, scope, dateRange?.FromInclusive, dateRange?.ToInclusive,
            activityType,
            customerIds.Select((id, index) => new AssistantQueryCustomerReference(index + 1, id)).ToArray(),
            interpretation.OverdueOnly, RangeKind: rangeKind, RangeDirection: temporal?.Direction,
            RangeUnit: temporal?.Unit, RangeAmount: temporal?.Amount);
    }

    private static AssistantQueryDateRangeResolution ResolveTemporalIntent(string queryText,
        AssistantQueryInterpretation interpretation, AssistantQueryConversationContext? previous,
        bool isRefinement, TimeZoneInfo timeZone, DateTime nowUtc)
    {
        if (interpretation.Intent is AssistantQueryIntent.RECORD_INSTRUCTION or AssistantQueryIntent.UNSUPPORTED or AssistantQueryIntent.AMBIGUOUS)
            return AssistantQueryDateRangeResolution.None;

        var temporal = interpretation.Temporal;
        if (temporal is { Kind: not AssistantQueryTemporalKind.NONE })
            return AssistantQueryDateRangeResolver.Resolve(temporal, previous, timeZone, nowUtc);

        if (interpretation.LookbackDays is { } legacyLookback && (temporal is null || temporal.Kind == AssistantQueryTemporalKind.NONE))
        {
            var legacy = new AssistantQueryTemporalIntent(AssistantQueryTemporalKind.ROLLING_WINDOW,
                AssistantQueryTemporalDirection.PAST, AssistantQueryTemporalUnit.DAY, legacyLookback);
            return AssistantQueryDateRangeResolver.Resolve(legacy, previous, timeZone, nowUtc);
        }

        if (temporal is null || temporal.Kind == AssistantQueryTemporalKind.NONE)
        {
            if (isRefinement && previous is not null && !AssistantQueryDateRangeResolver.HasTemporalCue(queryText))
                return ContextDateRange(previous);
            if (AssistantQueryDateRangeResolver.HasTemporalCue(queryText))
                return AssistantQueryDateRangeResolver.Resolve(queryText, timeZone, nowUtc);
        }
        return AssistantQueryDateRangeResolution.None;
    }

    private static AssistantQueryDateRangeResolution ContextDateRange(AssistantQueryConversationContext context)
    {
        if (context.RangeKind == AssistantQueryRangeKind.NONE && context.FromDate is null && context.ToDate is null)
            return AssistantQueryDateRangeResolution.None;
        var range = new AssistantQueryDateRange(context.FromDate, context.ToDate);
        return AssistantQueryDateRangeResolution.Resolved(range, new AssistantQueryAppliedPeriod(context.RangeKind,
            context.RangeDirection, context.RangeUnit, context.RangeAmount, context.FromDate, context.ToDate));
    }

    private static AssistantQueryDateRange? GetEffectiveRange(AssistantQueryIntent intent, AssistantQueryDateRange? resolved,
        bool overdueOnly, TimeZoneInfo timeZone, DateTime nowUtc)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, timeZone));
        if (intent == AssistantQueryIntent.PENDING_COMMITMENTS)
        {
            if (!overdueOnly) return resolved;
            var end = resolved?.ToInclusive is { } requestedEnd && requestedEnd < today ? requestedEnd : today;
            return new AssistantQueryDateRange(resolved?.FromInclusive, end);
        }
        if (intent is AssistantQueryIntent.RECENT_VISITS or AssistantQueryIntent.RECENT_CALLS)
        {
            var range = resolved ?? new AssistantQueryDateRange(today.AddDays(-29), today);
            var end = range.ToInclusive is { } requestedEnd && requestedEnd < today ? requestedEnd : today;
            return new AssistantQueryDateRange(range.FromInclusive ?? today.AddDays(-29), end);
        }
        if (intent == AssistantQueryIntent.UPCOMING_ACTIVITIES)
            return resolved ?? new AssistantQueryDateRange(today, today.AddDays(29));
        if (intent == AssistantQueryIntent.CUSTOMER_ACTIVITY_GAPS)
        {
            var range = resolved ?? new AssistantQueryDateRange(today.AddDays(-89), today);
            var end = range.ToInclusive is { } requestedEnd && requestedEnd < today ? requestedEnd : today;
            return new AssistantQueryDateRange(range.FromInclusive ?? today.AddDays(-89), end);
        }
        return resolved;
    }

    private static AssistantQueryAppliedPeriod? GetAppliedPeriod(AssistantQueryIntent intent,
        AssistantQueryAppliedPeriod? resolved, AssistantQueryDateRange? effectiveRange, bool overdueOnly,
        TimeZoneInfo timeZone, DateTime nowUtc)
    {
        if (effectiveRange is null) return null;
        if (resolved is not null && (!overdueOnly || resolved.ToDate == effectiveRange.ToInclusive)) return resolved;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, timeZone));
        var defaultKind = intent switch
        {
            AssistantQueryIntent.RECENT_VISITS or AssistantQueryIntent.RECENT_CALLS or AssistantQueryIntent.CUSTOMER_ACTIVITY_GAPS =>
                effectiveRange.FromInclusive == today.AddDays(intent == AssistantQueryIntent.CUSTOMER_ACTIVITY_GAPS ? -89 : -29)
                    ? AssistantQueryRangeKind.ROLLING_WINDOW : AssistantQueryRangeKind.ABSOLUTE_RANGE,
            AssistantQueryIntent.UPCOMING_ACTIVITIES => effectiveRange.FromInclusive == today && effectiveRange.ToInclusive == today.AddDays(29)
                    ? AssistantQueryRangeKind.ROLLING_WINDOW : AssistantQueryRangeKind.ABSOLUTE_RANGE,
            _ => AssistantQueryRangeKind.ABSOLUTE_RANGE
        };
        var isDefault = defaultKind == AssistantQueryRangeKind.ROLLING_WINDOW;
        var direction = intent switch
        {
            AssistantQueryIntent.UPCOMING_ACTIVITIES => AssistantQueryTemporalDirection.FUTURE,
            AssistantQueryIntent.RECENT_VISITS or AssistantQueryIntent.RECENT_CALLS or AssistantQueryIntent.CUSTOMER_ACTIVITY_GAPS => AssistantQueryTemporalDirection.PAST,
            _ => (AssistantQueryTemporalDirection?)null
        };
        AssistantQueryTemporalUnit? unit = isDefault ? AssistantQueryTemporalUnit.DAY : null;
        int? amount = isDefault ? intent == AssistantQueryIntent.CUSTOMER_ACTIVITY_GAPS ? 90 : 30 : null;
        return new AssistantQueryAppliedPeriod(defaultKind, direction, unit, amount, effectiveRange.FromInclusive, effectiveRange.ToInclusive);
    }

    private static AssistantQueryConversationContext? BuildConversationContext(
        AssistantQueryAnswer answer,
        AssistantQueryInterpretation interpretation,
        AssistantQueryDateRange? dateRange,
        Guid? customerFilterId,
        AssistantQueryAppliedPeriod? appliedPeriod)
    {
        if (answer.Status != "ANSWER" || !Enum.TryParse<AssistantQueryIntent>(answer.Intent, out var intent) ||
            intent is AssistantQueryIntent.UNSUPPORTED or AssistantQueryIntent.AMBIGUOUS or AssistantQueryIntent.RECORD_INSTRUCTION ||
            answer.Scope is not { } scope)
            return null;

        var customerIds = answer.Items
            .Select(item => string.Equals(item.RecordType, "CUSTOMER", StringComparison.Ordinal) ? item.RecordId : item.CustomerId)
            .Where(id => id is not null)
            .Select(id => id!.Value)
            .Distinct()
            .Take(10)
            .Select((id, index) => new AssistantQueryCustomerReference(index + 1, id))
            .ToArray();
        var activityType = intent switch
        {
            AssistantQueryIntent.RECENT_VISITS or AssistantQueryIntent.CUSTOMER_LAST_VISIT => AssistantQueryActivityType.VISIT,
            AssistantQueryIntent.RECENT_CALLS or AssistantQueryIntent.CUSTOMER_LAST_CALL => AssistantQueryActivityType.CALL,
            AssistantQueryIntent.UPCOMING_ACTIVITIES => interpretation.ActivityType,
            _ => null
        };
        return new(intent, scope, dateRange?.FromInclusive, dateRange?.ToInclusive, activityType, customerIds,
            interpretation.OverdueOnly, customerFilterId, appliedPeriod?.Kind ?? AssistantQueryRangeKind.NONE,
            appliedPeriod?.Direction, appliedPeriod?.Unit, appliedPeriod?.Amount);
    }

    private async Task<AssistantQueryAnswer> PendingCommitmentsAsync(
        AssistantQueryInterpretation interpretation,
        AssistantQueryDateRange? dateRange,
        AssistantQueryActor actor,
        TimeZoneInfo timeZone,
        DateTime nowUtc,
        string? transcript,
        CancellationToken cancellationToken)
    {
        var assignedUserId = interpretation.Scope == AssistantQueryScope.PERSONAL ? actor.UserId : null;
        if (interpretation.Scope == AssistantQueryScope.PERSONAL && assignedUserId is null)
            throw new AssistantQueryAuthorizationException();
        DateOnly? dueDateFrom = dateRange?.FromInclusive;
        DateOnly? dueDateTo = dateRange?.ToInclusive;
        if (interpretation.OverdueOnly)
        {
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, timeZone));
            dueDateTo = dueDateTo is { } requestedTo && requestedTo < today ? requestedTo : today;
        }

        var result = await commitments.ListAsync(
            new CommitmentListQuery(1, MaximumItems, CommitmentStatus.OPEN, null, assignedUserId, interpretation.ResolvedCustomerId, null, dueDateFrom, dueDateTo, false),
            cancellationToken);
        var items = result.Items.Select(item => new AssistantQueryItem(
            "COMMITMENT", item.Id, item.Description,
            item.DueDate is { } dueDate ? $"Due {dueDate:yyyy-MM-dd}; assigned commitment." : "No due date.",
            item.DueDate, null, item.Status.ToString(), "/commitments", item.CustomerId)).ToArray();
        var scopeText = interpretation.Scope == AssistantQueryScope.PERSONAL ? "assigned to you" : "in the team";
        var qualifier = interpretation.OverdueOnly ? "overdue open commitment(s)" : "open commitment(s)";
        var answer = result.Total == 0
            ? $"There are no {qualifier} {scopeText}."
            : $"There are {result.Total} {qualifier} {scopeText}. Showing the first {items.Length}.";
        return new AssistantQueryAnswer("ANSWER", "PENDING_COMMITMENTS", interpretation.Scope, answer,
            nowUtc, items, result.Total, result.Total > items.Length, null, transcript);
    }

    private async Task<AssistantQueryAnswer> RecentVisitsAsync(
        AssistantQueryInterpretation interpretation,
        AssistantQueryDateRange? dateRange,
        ActivityType activityType,
        AssistantQueryActor actor,
        TimeZoneInfo timeZone,
        DateTime nowUtc,
        string? transcript,
        CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, timeZone));
        var range = dateRange ?? new AssistantQueryDateRange(today.AddDays(-29), today);
        var fromUtc = range.FromInclusive is { } from
            ? StartOfLocalDateUtc(from, timeZone)
            : DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);
        var toUtc = range.ToInclusive is { } to ? EndOfLocalDateUtc(to, timeZone) : nowUtc;
        if (toUtc > nowUtc) toUtc = nowUtc;
        var responsibleUserId = interpretation.Scope == AssistantQueryScope.PERSONAL ? actor.UserId : null;
        if (interpretation.Scope == AssistantQueryScope.PERSONAL && responsibleUserId is null)
            throw new AssistantQueryAuthorizationException();

        var query = new ActivityTimelineQuery(null, null, activityType, ActivityStatus.COMPLETED, null,
            fromUtc, toUtc, ActivityTimelineSection.History, null, null, MaximumItems, false, responsibleUserId);
        var result = await activities.ListAsync(query, cancellationToken);
        var total = await activities.CountCompletedActivitiesSinceAsync(activityType, fromUtc, toUtc, responsibleUserId, null, cancellationToken);
        var items = result.Items.Select(item => new AssistantQueryItem(
            "ACTIVITY", item.Id, item.Title, null, null, item.StartsAtUtc,
            item.Status.ToString(), "/activities", item.CustomerId)).ToArray();
        var scopeText = interpretation.Scope == AssistantQueryScope.PERSONAL ? "you were responsible for" : "the team completed";
        var activityLabel = activityType == ActivityType.CALL ? "call(s)" : "visit(s)";
        var answer = total == 0
            ? $"No completed {activityLabel} were found in the requested period."
            : $"{scopeText} {total} {activityLabel} in the requested period. Showing the most recent {items.Length}.";
        var intent = activityType == ActivityType.CALL ? "RECENT_CALLS" : "RECENT_VISITS";
        return new AssistantQueryAnswer("ANSWER", intent, interpretation.Scope, answer,
            nowUtc, items, total, total > items.Length, null, transcript);
    }

    private async Task<AssistantQueryAnswer> UpcomingActivitiesAsync(
        AssistantQueryInterpretation interpretation,
        AssistantQueryDateRange? dateRange,
        AssistantQueryActor actor,
        TimeZoneInfo timeZone,
        DateTime nowUtc,
        string? transcript,
        CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, timeZone));
        var range = dateRange ?? new AssistantQueryDateRange(today, today.AddDays(29));
        var rangeStartUtc = range.FromInclusive is { } from ? StartOfLocalDateUtc(from, timeZone) : nowUtc;
        var fromUtc = rangeStartUtc < nowUtc ? nowUtc : rangeStartUtc;
        var toUtc = range.ToInclusive is { } to
            ? EndOfLocalDateUtc(to, timeZone)
            : DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc);
        var responsibleUserId = interpretation.Scope == AssistantQueryScope.PERSONAL ? actor.UserId : null;
        if (interpretation.Scope == AssistantQueryScope.PERSONAL && responsibleUserId is null)
            throw new AssistantQueryAuthorizationException();

        var requestedActivityType = interpretation.ActivityType switch
        {
            AssistantQueryActivityType.VISIT => ActivityType.VISIT,
            AssistantQueryActivityType.CALL => ActivityType.CALL,
            _ => (ActivityType?)null
        };
        var query = new ActivityTimelineQuery(interpretation.ResolvedCustomerId, null, requestedActivityType, ActivityStatus.PLANNED, null,
            fromUtc, toUtc, ActivityTimelineSection.Upcoming, null, null, MaximumItems, false, responsibleUserId);
        var result = await activities.ListAsync(query, cancellationToken);
        var total = fromUtc > toUtc
            ? 0
            : await activities.CountPlannedActivitiesInRangeAsync(fromUtc, toUtc, responsibleUserId, requestedActivityType, cancellationToken, interpretation.ResolvedCustomerId);
        var items = result.Items.Select(item => new AssistantQueryItem(
            "ACTIVITY", item.Id, item.Title, null, null, item.StartsAtUtc,
            item.Status.ToString(), "/activities", item.CustomerId)).ToArray();
        var answer = total == 0
            ? "No scheduled Activities were found in the requested period."
            : $"Found {total} scheduled Activity/Activities. Showing the first {items.Length}.";
        return new AssistantQueryAnswer("ANSWER", "UPCOMING_ACTIVITIES", interpretation.Scope, answer,
            nowUtc, items, total, total > items.Length, null, transcript);
    }

    private async Task<AssistantQueryAnswer> CustomerLastActivityAsync(
        AssistantQueryInterpretation interpretation,
        AssistantQueryDateRange? dateRange,
        ActivityType activityType,
        Customer? referencedCustomer,
        AssistantQueryActor actor,
        TimeZoneInfo timeZone,
        DateTime nowUtc,
        string? transcript,
        CancellationToken cancellationToken)
    {
        var mentionedName = interpretation.CustomerName?.Trim();
        if (referencedCustomer is null && string.IsNullOrWhiteSpace(mentionedName))
            return Clarification(AssistantQueryIntent.UNSUPPORTED, "AMBIGUOUS_CUSTOMER", "Which Customer do you mean? Please provide the full legal or trade name.", transcript);

        CustomerListItem? selectedCustomer = null;
        var totalCandidates = 0;
        IReadOnlyList<CustomerListItem> candidates = [];
        if (referencedCustomer is not null)
        {
            selectedCustomer = new CustomerListItem(referencedCustomer.Id, referencedCustomer.LegalName, referencedCustomer.TradeName,
                referencedCustomer.TaxIdentifier, referencedCustomer.TaxCountryCode, referencedCustomer.CommercialGroupId,
                referencedCustomer.Email, referencedCustomer.Phone, referencedCustomer.IsActive, referencedCustomer.CreationOrigin, referencedCustomer.UpdatedAtUtc);
        }
        else
        {
            var requestedName = mentionedName!;
            var search = await customers.ListAsync(
                new CustomerListQuery(null, null, null, null, requestedName, null, null, false,
                    "relevance", false, 1, 10), cancellationToken);
            var resolution = RankCustomerCandidates(search.Items, requestedName, search.Total);
            candidates = resolution.Candidates;
            totalCandidates = candidates.Count;
            if (resolution.Selected is null)
            {
                var candidateItems = candidates.Take(5).Select(item => new AssistantQueryItem(
                    "CUSTOMER", item.Id,
                    string.IsNullOrWhiteSpace(item.TradeName) ? item.LegalName : $"{item.LegalName} ({item.TradeName})",
                    null,
                    null, null, item.IsActive ? "ACTIVE" : "INACTIVE", $"/customers/{item.Id:D}")).ToArray();
                var message = candidateItems.Length > 0
                    ? "I found several relevant Customers. Select one to continue your original question."
                    : "I could not find that Customer. Please check the full legal or trade name and try again.";
                var clarificationIntentValue = activityType == ActivityType.CALL ? AssistantQueryIntent.CUSTOMER_LAST_CALL : AssistantQueryIntent.CUSTOMER_LAST_VISIT;
                var clarificationIntent = clarificationIntentValue.ToString();
                var assistantActivityType = activityType == ActivityType.CALL ? AssistantQueryActivityType.CALL : AssistantQueryActivityType.VISIT;
                var clarificationContext = candidateItems.Length == 0
                    ? null
                    : CreateCustomerResolutionContext(clarificationIntentValue, interpretation.Scope, dateRange, assistantActivityType,
                        interpretation, candidateItems.Select(item => item.RecordId).ToArray());
                return new AssistantQueryAnswer("CLARIFICATION", clarificationIntent, interpretation.Scope,
                    message, nowUtc, candidateItems, totalCandidates, totalCandidates > candidateItems.Length, "AMBIGUOUS_CUSTOMER", transcript,
                    clarificationContext);
            }
            selectedCustomer = resolution.Selected;
        }

        var customer = selectedCustomer!;
        var responsibleUserId = interpretation.Scope == AssistantQueryScope.PERSONAL ? actor.UserId : null;
        if (interpretation.Scope == AssistantQueryScope.PERSONAL && responsibleUserId is null)
            throw new AssistantQueryAuthorizationException();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, timeZone));
        var range = dateRange ?? new AssistantQueryDateRange(null, today);
        var fromUtc = range.FromInclusive is { } from
            ? StartOfLocalDateUtc(from, timeZone)
            : DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);
        var toUtc = range.ToInclusive is { } to ? EndOfLocalDateUtc(to, timeZone) : nowUtc;
        if (toUtc > nowUtc) toUtc = nowUtc;
        var query = new ActivityTimelineQuery(customer.Id, null, activityType, ActivityStatus.COMPLETED, null,
            fromUtc, toUtc, ActivityTimelineSection.History, null, null, MaximumItems, true, responsibleUserId);
        var result = await activities.ListAsync(query, cancellationToken);
        var total = await activities.CountCompletedActivitiesSinceAsync(activityType, fromUtc, toUtc, responsibleUserId, customer.Id, cancellationToken);
        var items = result.Items.Select(item => new AssistantQueryItem(
            "ACTIVITY", item.Id, item.Title, null, null, item.StartsAtUtc,
            item.Status.ToString(), "/activities", item.CustomerId)).ToArray();
        var scopeText = interpretation.Scope == AssistantQueryScope.PERSONAL ? "you were responsible for" : "the team completed";
        var activityLabel = activityType == ActivityType.CALL ? "call(s)" : "visit(s)";
        var activityNoun = activityType == ActivityType.CALL ? "call" : "visit";
        var intent = activityType == ActivityType.CALL ? "CUSTOMER_LAST_CALL" : "CUSTOMER_LAST_VISIT";
        var answer = total == 0
            ? $"No completed {activityLabel} were found for {customer.LegalName}."
            : $"The most recent completed {activityNoun} for {customer.LegalName} was {items[0].StartsAtUtc:yyyy-MM-dd}. {scopeText} {total} {activityLabel} in total.";
        return new AssistantQueryAnswer("ANSWER", intent, interpretation.Scope, answer,
            nowUtc, items.Take(1).ToArray(), total, total > 1, null, transcript);
    }

    private async Task<AssistantQueryAnswer> CustomerActivityGapsAsync(
        AssistantQueryInterpretation interpretation,
        AssistantQueryDateRange? dateRange,
        AssistantQueryActor actor,
        TimeZoneInfo timeZone,
        DateTime nowUtc,
        string? transcript,
        CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, timeZone));
        var range = dateRange ?? new AssistantQueryDateRange(today.AddDays(-89), today);
        if (range.FromInclusive is { } futureFrom && futureFrom > today)
            return Clarification(AssistantQueryIntent.UNSUPPORTED, "UNSUPPORTED_INTENT",
                "Customer activity gaps are checked against completed historical activity. Ask about scheduled Activities to inspect a future period.", transcript);
        var fromUtc = range.FromInclusive is { } from
            ? StartOfLocalDateUtc(from, timeZone)
            : DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);
        var toLocalDate = range.ToInclusive is { } requestedTo && requestedTo < today ? requestedTo : today;
        var toUtc = EndOfLocalDateUtc(toLocalDate, timeZone);
        var responsibleUserId = interpretation.Scope == AssistantQueryScope.PERSONAL ? actor.UserId : null;
        if (interpretation.Scope == AssistantQueryScope.PERSONAL && responsibleUserId is null)
            throw new AssistantQueryAuthorizationException();

        var firstPage = await customers.ListAsync(
            new CustomerListQuery(true, null, null, null, null, null, null, false,
                "legalName", false, 1, CustomerPageSize), cancellationToken);
        var customerCount = Math.Min(firstPage.Total, MaximumCustomersScanned);
        var pageCount = (int)Math.Ceiling(customerCount / (double)CustomerPageSize);
        var customerItems = new List<CustomerListItem>(customerCount);
        customerItems.AddRange(firstPage.Items);
        for (var page = 2; page <= pageCount; page++)
        {
            var result = await customers.ListAsync(
                new CustomerListQuery(true, null, null, null, null, null, null, false,
                    "legalName", false, page, CustomerPageSize), cancellationToken);
            customerItems.AddRange(result.Items);
        }

        var activeIds = customerItems.Select(item => item.Id).ToArray();
        var activeRecently = await activities.FindCustomerIdsWithActivitySinceAsync(
            activeIds, fromUtc, toUtc, responsibleUserId, cancellationToken);
        var gaps = customerItems
            .Where(item => !activeRecently.Contains(item.Id))
            .OrderBy(item => item.LegalName, StringComparer.Ordinal)
            .ToArray();
        var pageItems = gaps.Take(MaximumItems).Select(item => new AssistantQueryItem(
            "CUSTOMER", item.Id, item.LegalName, null, null, null,
            item.IsActive ? "ACTIVE" : "INACTIVE", $"/customers/{item.Id:D}")).ToArray();
        var incompleteScan = firstPage.Total > MaximumCustomersScanned;
        var scopeText = interpretation.Scope == AssistantQueryScope.PERSONAL ? "with no recent activity assigned to you" : "with no recent team activity";
        var answer = incompleteScan
            ? $"Found {gaps.Length} active customer(s) {scopeText} among the first {MaximumCustomersScanned} active customers checked in the requested period. More customers remain unchecked."
            : gaps.Length == 0
                ? $"All {firstPage.Total} active customers have completed activity in the requested period."
                : $"Found {gaps.Length} active customer(s) {scopeText} in the requested period. Showing the first {pageItems.Length}.";
        return new AssistantQueryAnswer("ANSWER", "CUSTOMER_ACTIVITY_GAPS", interpretation.Scope, answer,
            nowUtc, pageItems, gaps.Length, incompleteScan || gaps.Length > pageItems.Length, null, transcript);
    }

    private AssistantQueryAnswer Clarification(AssistantQueryIntent intent, string code, string text, string? transcript) =>
        new("CLARIFICATION", "UNSUPPORTED", null, text, timeProvider.GetUtcNow().UtcDateTime,
            [], 0, false, code, transcript);

    private static void RequirePermissions(AssistantQueryActor actor, params string[] permissions)
    {
        if (actor.IsIntegration && permissions.Any(permission => !actor.IntegrationPermissions.Contains(permission)))
            throw new AssistantQueryAuthorizationException();
    }

    private static void RequireIntentPermissions(AssistantQueryActor actor, AssistantQueryIntent intent)
    {
        switch (intent)
        {
            case AssistantQueryIntent.PENDING_COMMITMENTS:
                RequirePermissions(actor, "commitments.read");
                break;
            case AssistantQueryIntent.RECENT_VISITS:
            case AssistantQueryIntent.RECENT_CALLS:
            case AssistantQueryIntent.UPCOMING_ACTIVITIES:
                RequirePermissions(actor, "activities.read");
                break;
            case AssistantQueryIntent.CUSTOMER_LAST_VISIT:
            case AssistantQueryIntent.CUSTOMER_LAST_CALL:
            case AssistantQueryIntent.CUSTOMER_ACTIVITY_GAPS:
                RequirePermissions(actor, "customers.read", "activities.read");
                break;
        }
    }

    private static TimeZoneInfo ResolveTimeZone(string? timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId)) return TimeZoneInfo.Utc;
        try { return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId); }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            throw new AssistantQueryValidationException("timeZoneId", "timeZoneId must be a supported IANA time-zone identifier.");
        }
    }

    private static DateTime StartOfLocalDateUtc(DateOnly date, TimeZoneInfo timeZone)
    {
        var localMidnight = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        var adjustedMinutes = 0;
        while (timeZone.IsInvalidTime(localMidnight) && adjustedMinutes++ < 1_440)
            localMidnight = localMidnight.AddMinutes(1);
        if (timeZone.IsInvalidTime(localMidnight))
            throw new AssistantQueryValidationException("timeZoneId", "The local date boundary cannot be resolved in the supplied time zone.");
        if (timeZone.IsAmbiguousTime(localMidnight))
        {
            var earlierOffset = timeZone.GetAmbiguousTimeOffsets(localMidnight).Max();
            return DateTime.SpecifyKind(localMidnight - earlierOffset, DateTimeKind.Utc);
        }
        return TimeZoneInfo.ConvertTimeToUtc(localMidnight, timeZone);
    }

    private static DateTime EndOfLocalDateUtc(DateOnly date, TimeZoneInfo timeZone) =>
        StartOfLocalDateUtc(date.AddDays(1), timeZone).AddTicks(-1);
}

public sealed class AssistantQueryAuthorizationException : Exception { }

public sealed class AssistantQueryValidationException(string field, string message) : Exception(message)
{
    public string Field { get; } = field;
}
