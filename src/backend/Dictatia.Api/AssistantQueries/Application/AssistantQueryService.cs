using Dictatia.Api.Activities.Application;
using Dictatia.Api.Activities.Domain;
using Dictatia.Api.Commitments.Application;
using Dictatia.Api.Commitments.Domain;
using Dictatia.Api.Customers.Application;

namespace Dictatia.Api.AssistantQueries.Application;

public sealed class AssistantQueryService(
    IAssistantQueryIntentInterpreter interpreter,
    CommitmentService commitments,
    ActivityQueryService activities,
    CustomerQueryService customers,
    TimeProvider timeProvider)
{
    private const int MaximumItems = 25;
    private const int CustomerPageSize = 100;
    private const int MaximumCustomersScanned = 1_000;
    private const int MaximumLookbackDays = 3_660;

    public async Task<AssistantQueryAnswer> QueryAsync(
        string queryText,
        AssistantQueryActor actor,
        string? timeZoneId,
        string? transcribedQueryText,
        CancellationToken cancellationToken)
    {
        var timeZone = ResolveTimeZone(timeZoneId);
        var interpretation = await interpreter.InterpretAsync(queryText, cancellationToken);
        if (!Enum.IsDefined(interpretation.Intent) || !Enum.IsDefined(interpretation.Scope) ||
            interpretation.LookbackDays is < 1 or > MaximumLookbackDays ||
            interpretation.CustomerName is { Length: > 100 })
        {
            return Clarification(AssistantQueryIntent.UNSUPPORTED, "INVALID_INTENT_RESPONSE", "I could not safely interpret that question. Please rephrase it as a pending-commitment, recent-visit, customer-activity, or named-customer question.", transcribedQueryText);
        }

        if (actor.IsIntegration && interpretation.Scope == AssistantQueryScope.PERSONAL)
            throw new AssistantQueryAuthorizationException();
        RequireIntentPermissions(actor, interpretation.Intent);

        var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
        var dateRange = interpretation.Intent is AssistantQueryIntent.RECORD_INSTRUCTION or AssistantQueryIntent.UNSUPPORTED or AssistantQueryIntent.AMBIGUOUS
            ? AssistantQueryDateRangeResolution.None
            : AssistantQueryDateRangeResolver.Resolve(queryText, timeZone, nowUtc);
        if (dateRange.State == AssistantQueryDateRangeState.Unresolved)
            return Clarification(AssistantQueryIntent.UNSUPPORTED, "TEMPORAL_REFERENCE_UNRESOLVED",
                "I could not resolve the requested date period safely. Please specify an exact date or a clear period such as this week, next month, or the last 30 days.", transcribedQueryText);
        switch (interpretation.Intent)
        {
            case AssistantQueryIntent.PENDING_COMMITMENTS:
                return await PendingCommitmentsAsync(interpretation, dateRange.Range, actor, timeZone, nowUtc, transcribedQueryText, cancellationToken);
            case AssistantQueryIntent.RECENT_VISITS:
                return await RecentVisitsAsync(interpretation, dateRange.Range, actor, timeZone, nowUtc, transcribedQueryText, cancellationToken);
            case AssistantQueryIntent.UPCOMING_ACTIVITIES:
                return await UpcomingActivitiesAsync(interpretation, dateRange.Range, actor, timeZone, nowUtc, transcribedQueryText, cancellationToken);
            case AssistantQueryIntent.CUSTOMER_LAST_VISIT:
                return await CustomerLastVisitAsync(interpretation, dateRange.Range, actor, timeZone, nowUtc, transcribedQueryText, cancellationToken);
            case AssistantQueryIntent.CUSTOMER_ACTIVITY_GAPS:
                return await CustomerActivityGapsAsync(interpretation, dateRange.Range, actor, timeZone, nowUtc, transcribedQueryText, cancellationToken);
            case AssistantQueryIntent.RECORD_INSTRUCTION:
                return new AssistantQueryAnswer(
                    "PROPOSAL_REQUIRED", "RECORD_INSTRUCTION", interpretation.Scope,
                    "I did not create a draft or change CRM data. Use Private Notes to create or review a proposal, then confirm it explicitly.",
                    nowUtc, [], 0, false, "RECORD_REVIEW_REQUIRED", transcribedQueryText);
            case AssistantQueryIntent.AMBIGUOUS:
                return Clarification(AssistantQueryIntent.UNSUPPORTED, "AMBIGUOUS_INTENT", "I could not tell whether you want pending commitments, recent visits, customers without recent activity, or to record a new interaction. Which one do you mean?", transcribedQueryText);
            default:
                return Clarification(AssistantQueryIntent.UNSUPPORTED, "UNSUPPORTED_INTENT", "I can answer questions about pending commitments, recent visits, customers without recent activity, or the last visit to a named customer. Please rephrase your request.", transcribedQueryText);
        }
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

        var query = new ActivityTimelineQuery(null, null, ActivityType.VISIT, ActivityStatus.COMPLETED, null,
            fromUtc, toUtc, ActivityTimelineSection.History, null, null, MaximumItems, false, responsibleUserId);
        var result = await activities.ListAsync(query, cancellationToken);
        var total = await activities.CountCompletedVisitsSinceAsync(fromUtc, toUtc, responsibleUserId, null, cancellationToken);
        var items = result.Items.Select(item => new AssistantQueryItem(
            "ACTIVITY", item.Id, item.Title, null, null, item.StartsAtUtc,
            item.Status.ToString(), "/activities")).ToArray();
        var scopeText = interpretation.Scope == AssistantQueryScope.PERSONAL ? "you were responsible for" : "the team completed";
        var answer = total == 0
            ? "No completed visits were found in the requested period."
            : $"{scopeText} {total} visit(s) in the requested period. Showing the most recent {items.Length}.";
        return new AssistantQueryAnswer("ANSWER", "RECENT_VISITS", interpretation.Scope, answer,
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

        var query = new ActivityTimelineQuery(null, null, null, ActivityStatus.PLANNED, null,
            fromUtc, toUtc, ActivityTimelineSection.Upcoming, null, null, MaximumItems, false, responsibleUserId);
        var result = await activities.ListAsync(query, cancellationToken);
        var total = fromUtc > toUtc
            ? 0
            : await activities.CountPlannedActivitiesInRangeAsync(fromUtc, toUtc, responsibleUserId, cancellationToken);
        var items = result.Items.Select(item => new AssistantQueryItem(
            "ACTIVITY", item.Id, item.Title, null, null, item.StartsAtUtc,
            item.Status.ToString(), "/activities")).ToArray();
        var answer = total == 0
            ? "No scheduled Activities were found in the requested period."
            : $"Found {total} scheduled Activity/Activities. Showing the first {items.Length}.";
        return new AssistantQueryAnswer("ANSWER", "UPCOMING_ACTIVITIES", interpretation.Scope, answer,
            nowUtc, items, total, total > items.Length, null, transcript);
    }

    private async Task<AssistantQueryAnswer> CustomerLastVisitAsync(
        AssistantQueryInterpretation interpretation,
        AssistantQueryDateRange? dateRange,
        AssistantQueryActor actor,
        TimeZoneInfo timeZone,
        DateTime nowUtc,
        string? transcript,
        CancellationToken cancellationToken)
    {
        var mentionedName = interpretation.CustomerName?.Trim();
        if (string.IsNullOrWhiteSpace(mentionedName))
            return Clarification(AssistantQueryIntent.UNSUPPORTED, "AMBIGUOUS_CUSTOMER", "Which Customer do you mean? Please provide the full legal or trade name.", transcript);

        var search = await customers.ListAsync(
            new CustomerListQuery(null, null, null, null, mentionedName, null, null, false,
                "relevance", false, 1, 10), cancellationToken);
        var normalizedName = CustomerNormalization.NormalizeSearchValue(mentionedName);
        var exactMatches = search.Items.Where(item =>
            string.Equals(CustomerNormalization.NormalizeSearchValue(item.LegalName), normalizedName, StringComparison.Ordinal) ||
            string.Equals(CustomerNormalization.NormalizeSearchValue(item.TradeName), normalizedName, StringComparison.Ordinal)).ToArray();
        if (exactMatches.Length != 1)
        {
            var candidates = search.Items.Take(5).Select(item => new AssistantQueryItem(
                "CUSTOMER", item.Id,
                string.IsNullOrWhiteSpace(item.TradeName) ? item.LegalName : $"{item.LegalName} ({item.TradeName})",
                null,
                null, null, item.IsActive ? "ACTIVE" : "INACTIVE", $"/customers/{item.Id:D}")).ToArray();
            var message = exactMatches.Length > 1 || candidates.Length > 0
                ? "I found more than one possible Customer. Please ask again using the exact full legal or trade name. No Customer was selected."
                : "I could not find that Customer. Please check the full legal or trade name and try again.";
            return new AssistantQueryAnswer("CLARIFICATION", "CUSTOMER_LAST_VISIT", interpretation.Scope,
                message, nowUtc, candidates, search.Total, search.Total > candidates.Length, "AMBIGUOUS_CUSTOMER", transcript);
        }

        var customer = exactMatches[0];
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
        var query = new ActivityTimelineQuery(customer.Id, null, ActivityType.VISIT, ActivityStatus.COMPLETED, null,
            fromUtc, toUtc, ActivityTimelineSection.History, null, null, MaximumItems, true, responsibleUserId);
        var result = await activities.ListAsync(query, cancellationToken);
        var total = await activities.CountCompletedVisitsSinceAsync(fromUtc, toUtc, responsibleUserId, customer.Id, cancellationToken);
        var items = result.Items.Select(item => new AssistantQueryItem(
            "ACTIVITY", item.Id, item.Title, null, null, item.StartsAtUtc,
            item.Status.ToString(), "/activities")).ToArray();
        var scopeText = interpretation.Scope == AssistantQueryScope.PERSONAL ? "you were responsible for" : "the team completed";
        var answer = total == 0
            ? $"No completed visits were found for {customer.LegalName}."
            : $"The most recent completed visit for {customer.LegalName} was {items[0].StartsAtUtc:yyyy-MM-dd}. {scopeText} {total} visit(s) in total.";
        return new AssistantQueryAnswer("ANSWER", "CUSTOMER_LAST_VISIT", interpretation.Scope, answer,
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
            case AssistantQueryIntent.UPCOMING_ACTIVITIES:
                RequirePermissions(actor, "activities.read");
                break;
            case AssistantQueryIntent.CUSTOMER_LAST_VISIT:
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
