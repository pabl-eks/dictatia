using Dictatia.Api.Activities.Application;
using Dictatia.Api.Activities.Domain;
using Dictatia.Api.Commitments.Application;
using Dictatia.Api.Commitments.Domain;
using Dictatia.Api.Customers.Application;
using Dictatia.Api.Customers.Domain;
using System.Text.RegularExpressions;

namespace Dictatia.Api.AssistantQueries.Application;

public sealed class AssistantQueryService(
    IAssistantQueryIntentInterpreter interpreter,
    CommitmentService commitments,
    ActivityQueryService activities,
    CustomerQueryService customers,
    CustomerService customerService,
    TimeProvider timeProvider)
{
    private static readonly Regex FollowUpPrefix = new(@"^(?:and\b|what\s+about\b|how\s+about\b|y\b|que\s+hay\s+de\b|y\s+que\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private const int MaximumItems = 25;
    private const int CustomerPageSize = 100;
    private const int MaximumCustomersScanned = 1_000;
    private const int MaximumLookbackDays = 3_660;

    public async Task<AssistantQueryAnswer> QueryAsync(
        string queryText,
        AssistantQueryActor actor,
        string? timeZoneId,
        string? transcribedQueryText,
        CancellationToken cancellationToken,
        AssistantQueryConversationContext? conversationContext = null)
    {
        var timeZone = ResolveTimeZone(timeZoneId);
        var boundedContext = ValidateConversationContext(conversationContext);
        var interpretation = await interpreter.InterpretAsync(queryText, boundedContext, cancellationToken);
        if (!Enum.IsDefined(interpretation.Intent) || !Enum.IsDefined(interpretation.Scope) ||
            interpretation.LookbackDays is < 1 or > MaximumLookbackDays ||
            interpretation.CustomerName is { Length: > 100 } ||
            (interpretation.ActivityType is { } activityType && !Enum.IsDefined(activityType)) ||
            interpretation.CustomerReferenceOrdinal is < 1 or > 10 ||
            interpretation.CustomerReferenceOrdinal is not null && interpretation.Intent is not (AssistantQueryIntent.CUSTOMER_LAST_VISIT or AssistantQueryIntent.CUSTOMER_LAST_CALL))
        {
            return Clarification(AssistantQueryIntent.UNSUPPORTED, "INVALID_INTENT_RESPONSE", "I could not safely interpret that question. Please rephrase it as a pending-commitment, recent-visit, recent-call, customer-activity, or named-customer question.", transcribedQueryText);
        }

        if (actor.IsIntegration && interpretation.Scope == AssistantQueryScope.PERSONAL)
            throw new AssistantQueryAuthorizationException();
        RequireIntentPermissions(actor, interpretation.Intent);

        Customer? referencedCustomer = null;
        if (interpretation.CustomerReferenceOrdinal is { } ordinal)
        {
            var reference = boundedContext?.CustomerReferences.SingleOrDefault(item => item.Ordinal == ordinal);
            if (reference is null)
                return Clarification(AssistantQueryIntent.UNSUPPORTED, "AMBIGUOUS_CUSTOMER", "I cannot safely identify that Customer from the previous result. Please name the Customer again.", transcribedQueryText);
            referencedCustomer = await customerService.GetAsync(reference.CustomerId, cancellationToken);
            if (referencedCustomer is null)
                return Clarification(AssistantQueryIntent.UNSUPPORTED, "AMBIGUOUS_CUSTOMER", "That Customer is no longer available. Please search for the Customer again.", transcribedQueryText);
            interpretation = interpretation with { CustomerName = referencedCustomer.LegalName, ResolvedCustomerId = referencedCustomer.Id };
        }

        var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
        var dateRange = interpretation.Intent is AssistantQueryIntent.RECORD_INSTRUCTION or AssistantQueryIntent.UNSUPPORTED or AssistantQueryIntent.AMBIGUOUS
            ? AssistantQueryDateRangeResolution.None
            : AssistantQueryDateRangeResolver.Resolve(queryText, timeZone, nowUtc);
        if (dateRange.State == AssistantQueryDateRangeState.None && boundedContext is { } previous &&
            (previous.Intent == interpretation.Intent || FollowUpPrefix.IsMatch(queryText.Trim().TrimStart('¿', '¡', ' ', '\t'))))
            dateRange = AssistantQueryDateRangeResolution.Resolved(previous.FromDate, previous.ToDate);
        if (dateRange.State == AssistantQueryDateRangeState.Unresolved)
            return Clarification(AssistantQueryIntent.UNSUPPORTED, "TEMPORAL_REFERENCE_UNRESOLVED",
                "I could not resolve the requested date period safely. Please specify an exact date or a clear period such as this week, next month, or the last 30 days.", transcribedQueryText);

        if (interpretation.ActivityType is null && boundedContext is { } previousContext && previousContext.Intent == interpretation.Intent)
            interpretation = interpretation with { ActivityType = previousContext.ActivityType };

        var answer = interpretation.Intent switch
        {
            AssistantQueryIntent.PENDING_COMMITMENTS => await PendingCommitmentsAsync(interpretation, dateRange.Range, actor, timeZone, nowUtc, transcribedQueryText, cancellationToken),
            AssistantQueryIntent.RECENT_VISITS => await RecentVisitsAsync(interpretation, dateRange.Range, ActivityType.VISIT, actor, timeZone, nowUtc, transcribedQueryText, cancellationToken),
            AssistantQueryIntent.RECENT_CALLS => await RecentVisitsAsync(interpretation, dateRange.Range, ActivityType.CALL, actor, timeZone, nowUtc, transcribedQueryText, cancellationToken),
            AssistantQueryIntent.UPCOMING_ACTIVITIES => await UpcomingActivitiesAsync(interpretation, dateRange.Range, actor, timeZone, nowUtc, transcribedQueryText, cancellationToken),
            AssistantQueryIntent.CUSTOMER_LAST_VISIT => await CustomerLastActivityAsync(interpretation, dateRange.Range, ActivityType.VISIT, referencedCustomer, actor, timeZone, nowUtc, transcribedQueryText, cancellationToken),
            AssistantQueryIntent.CUSTOMER_LAST_CALL => await CustomerLastActivityAsync(interpretation, dateRange.Range, ActivityType.CALL, referencedCustomer, actor, timeZone, nowUtc, transcribedQueryText, cancellationToken),
            AssistantQueryIntent.CUSTOMER_ACTIVITY_GAPS => await CustomerActivityGapsAsync(interpretation, dateRange.Range, actor, timeZone, nowUtc, transcribedQueryText, cancellationToken),
            AssistantQueryIntent.RECORD_INSTRUCTION => new AssistantQueryAnswer(
                    "PROPOSAL_REQUIRED", "RECORD_INSTRUCTION", interpretation.Scope,
                    "I did not create a draft or change CRM data. Use Private Notes to create or review a proposal, then confirm it explicitly.",
                    nowUtc, [], 0, false, "RECORD_REVIEW_REQUIRED", transcribedQueryText),
            AssistantQueryIntent.AMBIGUOUS => Clarification(AssistantQueryIntent.UNSUPPORTED, "AMBIGUOUS_INTENT", "I could not tell whether you want pending commitments, recent visits or calls, customers without recent activity, or to record a new interaction. Which one do you mean?", transcribedQueryText),
            _ => Clarification(AssistantQueryIntent.UNSUPPORTED, "UNSUPPORTED_INTENT", "I can answer questions about pending commitments, recent visits or calls, customers without recent activity, or the last visit or call to a named Customer. Please rephrase your request.", transcribedQueryText)
        };

        return answer with { ConversationContext = BuildConversationContext(answer, interpretation, dateRange.Range) };
    }

    public static AssistantQueryConversationContext? ValidateConversationContext(AssistantQueryConversationContext? context)
    {
        if (context is null) return null;
        if (!Enum.IsDefined(context.Intent) || context.Intent is AssistantQueryIntent.RECORD_INSTRUCTION or AssistantQueryIntent.UNSUPPORTED or AssistantQueryIntent.AMBIGUOUS || !Enum.IsDefined(context.Scope) ||
            context.ActivityType is { } activityType && !Enum.IsDefined(activityType) ||
            context.CustomerReferences is null || context.CustomerReferences.Count > 10 ||
            context.CustomerReferences.Any(reference => reference is null || reference.Ordinal is < 1 or > 10 || reference.CustomerId == Guid.Empty) ||
            context.CustomerReferences.Select(reference => reference.Ordinal).Distinct().Count() != context.CustomerReferences.Count ||
            context.CustomerReferences.Select(reference => reference.CustomerId).Distinct().Count() != context.CustomerReferences.Count ||
            context.FromDate is { } from && context.ToDate is { } to && (from > to || to.DayNumber - from.DayNumber > MaximumLookbackDays))
            throw new AssistantQueryValidationException("conversationContext", "conversationContext contains invalid or excessive semantic state.");

        return context with { CustomerReferences = context.CustomerReferences.OrderBy(reference => reference.Ordinal).ToArray() };
    }

    private static AssistantQueryConversationContext? BuildConversationContext(
        AssistantQueryAnswer answer,
        AssistantQueryInterpretation interpretation,
        AssistantQueryDateRange? dateRange)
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
        return new(intent, scope, dateRange?.FromInclusive, dateRange?.ToInclusive, activityType, customerIds);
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
            new CommitmentListQuery(1, MaximumItems, CommitmentStatus.OPEN, null, assignedUserId, null, null, dueDateFrom, dueDateTo, false),
            cancellationToken);
        var items = result.Items.Select(item => new AssistantQueryItem(
            "COMMITMENT", item.Id, item.Description,
            item.DueDate is { } dueDate ? $"Due {dueDate:yyyy-MM-dd}; assigned commitment." : "No due date.",
            item.DueDate, null, item.Status.ToString(), "/commitments")).ToArray();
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
        var query = new ActivityTimelineQuery(null, null, requestedActivityType, ActivityStatus.PLANNED, null,
            fromUtc, toUtc, ActivityTimelineSection.Upcoming, null, null, MaximumItems, false, responsibleUserId);
        var result = await activities.ListAsync(query, cancellationToken);
        var total = fromUtc > toUtc
            ? 0
            : await activities.CountPlannedActivitiesInRangeAsync(fromUtc, toUtc, responsibleUserId, requestedActivityType, cancellationToken);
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
            var search = await customers.ListAsync(
                new CustomerListQuery(null, null, null, null, mentionedName, null, null, false,
                    "relevance", false, 1, 10), cancellationToken);
            var normalizedName = CustomerNormalization.NormalizeSearchValue(mentionedName);
            var exactMatches = search.Items.Where(item =>
                string.Equals(CustomerNormalization.NormalizeSearchValue(item.LegalName), normalizedName, StringComparison.Ordinal) ||
                string.Equals(CustomerNormalization.NormalizeSearchValue(item.TradeName), normalizedName, StringComparison.Ordinal)).ToArray();
            totalCandidates = search.Total;
            candidates = search.Items;
            if (exactMatches.Length != 1)
            {
                var candidateItems = candidates.Take(5).Select(item => new AssistantQueryItem(
                    "CUSTOMER", item.Id,
                    string.IsNullOrWhiteSpace(item.TradeName) ? item.LegalName : $"{item.LegalName} ({item.TradeName})",
                    null,
                    null, null, item.IsActive ? "ACTIVE" : "INACTIVE", $"/customers/{item.Id:D}")).ToArray();
                var message = exactMatches.Length > 1 || candidateItems.Length > 0
                    ? "I found more than one possible Customer. Please ask again using the exact full legal or trade name. No Customer was selected."
                    : "I could not find that Customer. Please check the full legal or trade name and try again.";
                var clarificationIntent = activityType == ActivityType.CALL ? "CUSTOMER_LAST_CALL" : "CUSTOMER_LAST_VISIT";
                return new AssistantQueryAnswer("CLARIFICATION", clarificationIntent, interpretation.Scope,
                    message, nowUtc, candidateItems, totalCandidates, totalCandidates > candidateItems.Length, "AMBIGUOUS_CUSTOMER", transcript);
            }
            selectedCustomer = exactMatches[0];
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
