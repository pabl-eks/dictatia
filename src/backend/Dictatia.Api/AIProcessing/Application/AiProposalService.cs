using Dictatia.Api.Shared.Application;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Dictatia.Api.AIProcessing.Domain;
using Dictatia.Api.Activities.Application;
using Dictatia.Api.Activities.Domain;
using Dictatia.Api.Commitments.Application;
using Dictatia.Api.Commitments.Domain;
using Dictatia.Api.Customers.Application;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Infrastructure;
using Dictatia.Api.Recordings.Application;
using Dictatia.Api.AIProcessing.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Dictatia.Api.AIProcessing.Application;

public sealed record AiProposalOperationResult(AiProposal? Proposal, bool Replayed, string? ConflictCode,
    Dictionary<string, string[]> Errors, AiProposalConfirmationReceipt? Receipt = null)
{
    public static AiProposalOperationResult Success(AiProposal proposal, bool replayed = false) => new(proposal, replayed, null, []);
    public static AiProposalOperationResult Conflict(string code) => new(null, false, code, []);
    public static AiProposalOperationResult Validation(Dictionary<string, string[]> errors) => new(null, false, null, errors);
}

/// <summary>Owns the private proposal lifecycle and coordinates the single human-confirmed CRM transaction.</summary>
public sealed class AiProposalService(
    DictatiaDbContext db,
    IPrivateNoteJobSource recordings,
    ActivityService activities,
    CommitmentService commitments,
    CustomerService customers,
    CustomerQueryService customerQueries,
    ActiveMembershipService memberships,
    TimeProvider timeProvider)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() }
    };
    private static readonly HashSet<string> SupportedKinds = new(StringComparer.Ordinal)
    {
        "CUSTOMER_MENTION", "CONTACT_MENTION", "VISIT_PURPOSE", "CUSTOMER_NEED", "PRODUCT_MENTION",
        "COMPETITOR_MENTION", "ACTIVITY", "PENDING_ACTION", "COMMITMENT", "DATE", "FOLLOW_UP", "COMMERCIAL_SIGNAL"
    };
    private static readonly Regex ActivityVisit = new(@"\b(visita(?:s)?|visit[ée]|visitamos|he visitado|hemos visitado|visit(?:ed|s)?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex ActivityCall = new(@"\b(llamada|llam[eé]|call|phone call)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex ActivityMeeting = new(@"\b(reuni[oó]n|meeting)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex CompletedActivity = new(@"\b(he visitado|hemos visitado|visit[eé]|visitamos|realic[eé]|realizamos|he realizado|hemos realizado|se ha realizado|se realiz[oó]|fue realizada|se complet[oó]|completamos|finaliz[oó]|termin[oó]|tuvo lugar|visited|completed|finished)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex PlannedActivity = new(@"\b(visitar[eé]|visitaremos|voy a visitar|vamos a visitar|se realizar[aá]|tendremos|est[aá] prevista|est[aá] previsto|programad[ao]|will visit|scheduled|planned)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex NumericTime = new(@"(?<!\d)(?<hour>0?\d|1\d|2[0-3]):(?<minute>[0-5]\d)(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex SpokenTime = new(@"(?i)\b(?<hour>una|un|dos|tres|cuatro|cinco|seis|siete|ocho|nueve|diez|once|doce)(?:\s+y\s+(?<fraction>media|cuarto))?\s+de\s+la\s+(?<period>ma\u00f1ana|tarde|noche)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex CompletedVisitPhrase = new(@"\b(?:salgo|acabo|vengo)\s+de\s+(?:realizar|hacer)\s+(?:una\s+)?(?:visita|reuni[o\u00f3]n|actividad)\b|\b(?:visita|reuni[o\u00f3]n|actividad)[^.;!?]{0,160}\b(?:ha\s+)?(?:terminado|finalizado|concluido|acabado)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex LexicalToken = new(@"[\p{L}\p{N}]{4,}", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly HashSet<string> ProposalStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "para", "con", "sobre", "desde", "hasta", "antes", "despues", "después", "cliente", "nosotros", "nuestro", "nuestra"
    };

    public async Task<(AiProposalOperationResult Result, AiProposalResponse? Response)> CreateAsync(
        Guid ownerUserId, Guid jobId, string timeZoneId, string idempotencyKey, CancellationToken cancellationToken)
    {
        if (!IsValidTimeZone(timeZoneId)) return (AiProposalOperationResult.Validation(Error("timeZoneId", "A supported IANA time zone is required.")), null);
        if (!ValidKey(idempotencyKey)) return (AiProposalOperationResult.Validation(Error("Idempotency-Key", "A 16 to 128 character key is required.")), null);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var job = await db.AiJobs.FromSqlInterpolated($"SELECT * FROM \"dictatia\".\"AIJobs\" WHERE \"Id\" = {jobId} AND \"OwnerUserId\" = {ownerUserId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
        if (job is null) return (AiProposalOperationResult.Conflict("not_found"), null);
        if (job.Status != AiJobStatuses.Completed || job.ResultJson is null)
            return (AiProposalOperationResult.Conflict("ai_job_not_completed"), null);

        var nowUtc = timeProvider.GetUtcNow();
        var now = nowUtc.UtcDateTime;
        var requestFingerprint = Fingerprint($"{ownerUserId:D}|{jobId:D}|{timeZoneId}");
        var keyUse = await db.AiProposals.SingleOrDefaultAsync(item => item.OwnerUserId == ownerUserId && item.CreationIdempotencyKey == idempotencyKey, cancellationToken);
        if (keyUse is not null && keyUse.CreationIdempotencyExpiresAtUtc > now)
        {
            if (keyUse.CreationRequestFingerprint != requestFingerprint) return (AiProposalOperationResult.Conflict("idempotency_conflict"), null);
            await transaction.CommitAsync(cancellationToken);
            return (AiProposalOperationResult.Success(keyUse, replayed: true), await GetAsync(ownerUserId, keyUse.Id, cancellationToken));
        }
        if (keyUse?.ReleaseExpiredCreationIdempotencyKey(now) == true) await db.SaveChangesAsync(cancellationToken);

        var existing = await db.AiProposals.SingleOrDefaultAsync(item => item.AiJobId == jobId, cancellationToken);
        if (existing is not null)
        {
            if (existing.OwnerUserId != ownerUserId) return (AiProposalOperationResult.Conflict("not_found"), null);
            await transaction.CommitAsync(cancellationToken);
            return (AiProposalOperationResult.Success(existing, replayed: true), await ToResponseAsync(existing, job, cancellationToken));
        }

        if (!TryReadSnapshot(job, out var snapshot)) return (AiProposalOperationResult.Conflict("ai_job_result_unsupported"), null);
        var captureTimes = await recordings.GetJobClipCaptureTimesAsync(ownerUserId, job.PrivateNoteId, job.SourceClipIds, cancellationToken);
        var draft = BuildDraft(job.Id, snapshot, captureTimes ?? [], timeZoneId, nowUtc);
        var sourceIds = snapshot.Items.Select((_, index) => StableId(job.Id, index)).ToArray();
        var proposal = new AiProposal(ownerUserId, jobId, snapshot.ResultSchemaVersion,
            snapshot.ExtractionSchemaVersion, sourceIds, JsonSerializer.Serialize(draft, JsonOptions), idempotencyKey,
            requestFingerprint, now);
        db.AiProposals.Add(proposal);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return (AiProposalOperationResult.Success(proposal), await ToResponseAsync(proposal, job, cancellationToken));
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            await transaction.RollbackAsync(cancellationToken);
            var winner = await db.AiProposals.SingleOrDefaultAsync(item => item.AiJobId == jobId && item.OwnerUserId == ownerUserId, cancellationToken);
            var winnerJob = await db.AiJobs.AsNoTracking().SingleOrDefaultAsync(item => item.Id == jobId && item.OwnerUserId == ownerUserId, cancellationToken);
            return winner is null || winnerJob is null
                ? (AiProposalOperationResult.Conflict("idempotency_conflict"), null)
                : (AiProposalOperationResult.Success(winner, replayed: true), await ToResponseAsync(winner, winnerJob, cancellationToken));
        }
    }

    public async Task<AiProposalResponse?> GetAsync(Guid ownerUserId, Guid proposalId, CancellationToken cancellationToken)
    {
        var versioned = await GetVersionedAsync(ownerUserId, proposalId, cancellationToken);
        return versioned.Response;
    }

    public async Task<(AiProposalResponse? Response, Guid? ConcurrencyToken)> GetVersionedAsync(
        Guid ownerUserId, Guid proposalId, CancellationToken cancellationToken)
    {
        var proposal = await db.AiProposals.AsNoTracking().SingleOrDefaultAsync(item => item.Id == proposalId && item.OwnerUserId == ownerUserId, cancellationToken);
        if (proposal is null) return (null, null);
        var job = await db.AiJobs.AsNoTracking().SingleOrDefaultAsync(item => item.Id == proposal.AiJobId && item.OwnerUserId == ownerUserId, cancellationToken);
        return job is null ? (null, null) : (await ToResponseAsync(proposal, job, cancellationToken), proposal.ConcurrencyToken);
    }

    public async Task<AiProposalCustomerMatchesResponse?> GetCustomerMatchesAsync(
        Guid ownerUserId, Guid proposalId, CancellationToken cancellationToken)
    {
        var proposal = await db.AiProposals.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == proposalId && item.OwnerUserId == ownerUserId, cancellationToken);
        if (proposal is null) return null;
        var job = await db.AiJobs.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == proposal.AiJobId && item.OwnerUserId == ownerUserId, cancellationToken);
        if (job is null || !TryReadSnapshot(job, out var snapshot)) return null;

        var mentions = snapshot.Items.Select((item, index) => (item, sourceId: StableId(job.Id, index)))
            .Where(value => value.item.Kind == "CUSTOMER_MENTION" && !string.IsNullOrWhiteSpace(value.item.Text))
            .Take(20).ToArray();
        var unambiguousVisitMention = mentions.Length == 1 &&
            (ActivityVisit.IsMatch(mentions[0].item.Evidence) || snapshot.Items.Any(item =>
                item.ClipId == mentions[0].item.ClipId &&
                (item.Interpretation?.ActivityType == "VISIT" || ActivityVisit.IsMatch(item.Evidence))));

        var results = new List<AiProposalCustomerMentionMatches>(mentions.Length);
        foreach (var (item, sourceId) in mentions)
        {
            var matches = await customerQueries.FindProposalMatchesAsync(item.Text, cancellationToken);
            var exactCount = matches.Count(match => match.IsExact);
            var status = !unambiguousVisitMention ? "AMBIGUOUS_MENTION" : exactCount > 1 ? "MULTIPLE_EXACT_MATCHES"
                : exactCount == 1 ? "EXACT_MATCH" : matches.Count > 0 ? "POSSIBLE_MATCHES" : "NO_MATCH";
            results.Add(new AiProposalCustomerMentionMatches(sourceId, item.Text.Trim(), status,
                matches.Take(10).Select(match => new AiProposalCustomerCandidate(match.CustomerId,
                    match.DisplayName, match.IsExact ? "EXACT" : "POSSIBLE")).ToArray()));
        }
        var draft = DeserializeDraft(proposal.DraftJson, proposal.ProposalSchemaVersion);
        var newCustomer = draft.Activity.NewCustomer;
        if (newCustomer is null)
            return new AiProposalCustomerMatchesResponse(results, [], "NO_DRAFT");
        if (string.IsNullOrWhiteSpace(newCustomer.LegalName) && string.IsNullOrWhiteSpace(newCustomer.TradeName))
            return new AiProposalCustomerMatchesResponse(results, [], "NEEDS_INPUT");

        var newCustomerMatches = await customerQueries.FindProposalMatchesAsync(
            newCustomer.LegalName, newCustomer.TradeName, cancellationToken);
        var exactNewCustomerCount = newCustomerMatches.Count(match => match.IsExact);
        var newCustomerStatus = exactNewCustomerCount > 1 ? "MULTIPLE_EXACT_MATCHES" : exactNewCustomerCount == 1 ? "EXACT_MATCH"
            : newCustomerMatches.Count > 0 ? "POSSIBLE_MATCHES" : "NO_MATCH";
        var newCustomerCandidates = newCustomerMatches.Take(10)
            .Select(match => new AiProposalCustomerCandidate(match.CustomerId, match.DisplayName,
                match.IsExact ? "EXACT" : "POSSIBLE")).ToArray();
        return new AiProposalCustomerMatchesResponse(results, newCustomerCandidates, newCustomerStatus);
    }

    public async Task<AiProposalListResponse> ListAsync(Guid ownerUserId, AiProposalListQuery query, CancellationToken cancellationToken)
    {
        var proposals = db.AiProposals.AsNoTracking().Where(item => item.OwnerUserId == ownerUserId);
        if (query.PrivateNoteId is { } noteId)
            proposals = proposals.Where(item => db.AiJobs.Any(job => job.Id == item.AiJobId && job.PrivateNoteId == noteId && job.OwnerUserId == ownerUserId));
        if (query.State is { Length: > 0 } state) proposals = proposals.Where(item => item.State == state);
        var total = await proposals.CountAsync(cancellationToken);
        var rows = await proposals.OrderByDescending(item => item.UpdatedAtUtc).ThenByDescending(item => item.Id)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(cancellationToken);
        var items = new List<AiProposalListItem>(rows.Count);
        foreach (var proposal in rows)
        {
            var job = await db.AiJobs.AsNoTracking().SingleOrDefaultAsync(item => item.Id == proposal.AiJobId && item.OwnerUserId == ownerUserId, cancellationToken);
            if (job is null || !TryReadSnapshot(job, out var snapshot)) continue;
            var draft = DeserializeDraft(proposal.DraftJson, proposal.ProposalSchemaVersion);
            items.Add(new AiProposalListItem(proposal.Id, proposal.AiJobId, job.PrivateNoteId, proposal.State,
                draft.Activity.Summary ?? snapshot.Summary, proposal.UpdatedAtUtc));
        }
        return new AiProposalListResponse(items, query.Page, query.PageSize, total);
    }

    public async Task<AiProposalOperationResult> UpdateAsync(Guid ownerUserId, Guid proposalId, JsonObject patch,
        string? ifMatch, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) return AiProposalOperationResult.Conflict("precondition_required");
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var proposal = await LockProposalAsync(ownerUserId, proposalId, cancellationToken);
        if (proposal is null) return AiProposalOperationResult.Conflict("not_found");
        if (!await memberships.LockActiveAsync(ownerUserId, cancellationToken)) return AiProposalOperationResult.Conflict("unauthorized");
        if (!CustomerService.ETagMatches(proposal.ConcurrencyToken, ifMatch)) return AiProposalOperationResult.Conflict("precondition_failed");
        if (proposal.State != AiProposalStates.Draft) return AiProposalOperationResult.Conflict(proposal.State == AiProposalStates.Confirmed ? "proposal_already_confirmed" : "proposal_discarded");
        var job = await db.AiJobs.AsNoTracking().SingleOrDefaultAsync(item => item.Id == proposal.AiJobId && item.OwnerUserId == ownerUserId, cancellationToken);
        if (job is null || !TryReadSnapshot(job, out var snapshot)) return AiProposalOperationResult.Conflict("not_found");
        if (!TryMergeDraft(proposal.DraftJson, proposal.ProposalSchemaVersion, patch, out var merged, out var errors)) return AiProposalOperationResult.Validation(errors);
        if (!ValidateDraft(merged!, proposal, snapshot, out errors)) return AiProposalOperationResult.Validation(errors);
        proposal.UpdateDraft(JsonSerializer.Serialize(merged, JsonOptions), timeProvider.GetUtcNow().UtcDateTime);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return AiProposalOperationResult.Success(proposal);
        }
        catch (DbUpdateConcurrencyException)
        {
            return AiProposalOperationResult.Conflict("precondition_failed");
        }
    }

    public Task<AiProposalOperationResult> DiscardAsync(Guid ownerUserId, Guid proposalId, string? ifMatch, CancellationToken cancellationToken) =>
        ChangeStateAsync(ownerUserId, proposalId, ifMatch, restore: false, cancellationToken);

    public Task<AiProposalOperationResult> RestoreAsync(Guid ownerUserId, Guid proposalId, string? ifMatch, CancellationToken cancellationToken) =>
        ChangeStateAsync(ownerUserId, proposalId, ifMatch, restore: true, cancellationToken);

    private async Task<AiProposalOperationResult> ChangeStateAsync(Guid ownerUserId, Guid proposalId, string? ifMatch, bool restore, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) return AiProposalOperationResult.Conflict("precondition_required");
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var proposal = await LockProposalAsync(ownerUserId, proposalId, cancellationToken);
        if (proposal is null) return AiProposalOperationResult.Conflict("not_found");
        if (!CustomerService.ETagMatches(proposal.ConcurrencyToken, ifMatch)) return AiProposalOperationResult.Conflict("precondition_failed");
        if (restore && !await db.AiJobs.AnyAsync(item => item.Id == proposal.AiJobId && item.OwnerUserId == ownerUserId, cancellationToken))
            return AiProposalOperationResult.Conflict("not_found");
        try
        {
            var changed = restore ? proposal.Restore(timeProvider.GetUtcNow().UtcDateTime) : proposal.Discard(timeProvider.GetUtcNow().UtcDateTime);
            if (changed) await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return AiProposalOperationResult.Success(proposal);
        }
        catch (InvalidOperationException)
        {
            return AiProposalOperationResult.Conflict("proposal_already_confirmed");
        }
    }

    public async Task<AiProposalOperationResult> ConfirmAsync(Guid ownerUserId, Guid proposalId, string? ifMatch,
        string idempotencyKey, CancellationToken cancellationToken)
    {
        if (!ValidKey(idempotencyKey)) return AiProposalOperationResult.Validation(Error("Idempotency-Key", "A 16 to 128 character key is required."));
        if (string.IsNullOrWhiteSpace(ifMatch)) return AiProposalOperationResult.Conflict("precondition_required");
        if (!await memberships.IsActiveAsync(ownerUserId, cancellationToken)) return AiProposalOperationResult.Conflict("unauthorized");
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var proposal = await LockProposalAsync(ownerUserId, proposalId, cancellationToken);
        if (proposal is null) return AiProposalOperationResult.Conflict("not_found");
        if (!await memberships.LockActiveAsync(ownerUserId, cancellationToken)) return AiProposalOperationResult.Conflict("unauthorized");
        var fingerprint = Fingerprint($"{ownerUserId:D}|{proposalId:D}|{proposal.DraftJson}");
        if (proposal.State == AiProposalStates.Confirmed)
        {
            if (proposal.ConfirmationIdempotencyKey != idempotencyKey || proposal.ConfirmationRequestFingerprint != fingerprint)
                return AiProposalOperationResult.Conflict("proposal_already_confirmed");
            var replayReceipt = JsonSerializer.Deserialize<AiProposalConfirmationReceipt>(proposal.ConfirmationReceiptJson!, JsonOptions);
            await transaction.CommitAsync(cancellationToken);
            return new AiProposalOperationResult(proposal, true, null, [], replayReceipt);
        }
        if (!CustomerService.ETagMatches(proposal.ConcurrencyToken, ifMatch ?? string.Empty))
            return AiProposalOperationResult.Conflict(string.IsNullOrWhiteSpace(ifMatch) ? "precondition_required" : "precondition_failed");
        if (proposal.State != AiProposalStates.Draft) return AiProposalOperationResult.Conflict("proposal_discarded");
        var job = await db.AiJobs.AsNoTracking().SingleOrDefaultAsync(item => item.Id == proposal.AiJobId && item.OwnerUserId == ownerUserId, cancellationToken);
        if (job is null || !TryReadSnapshot(job, out var snapshot)) return AiProposalOperationResult.Conflict("not_found");
        var draft = DeserializeDraft(proposal.DraftJson, proposal.ProposalSchemaVersion);
        if (!ValidateDraft(draft, proposal, snapshot, out var validationErrors, requireConfirmation: true))
            return AiProposalOperationResult.Validation(validationErrors);

        Guid actorCustomerId;
        Guid? createdCustomerId = null;
        if (draft.Activity.CustomerId is { } selectedCustomerId)
        {
            actorCustomerId = selectedCustomerId;
        }
        else
        {
            var newCustomer = draft.Activity.NewCustomer!;
            var candidates = await customerQueries.FindDuplicatesAsync(newCustomer.LegalName, newCustomer.TradeName, null, cancellationToken);
            var candidateIds = candidates.Select(candidate => candidate.Id).ToHashSet();
            var acknowledgedIds = (draft.Activity.AcknowledgedDuplicateIds ?? []).ToHashSet();
            if (candidateIds.Count > 0 &&
                (draft.Activity.CustomerDecisionState != "USER_CONFIRMED_DISTINCT" || !candidateIds.SetEquals(acknowledgedIds)) ||
                candidateIds.Count == 0 && acknowledgedIds.Count > 0)
                return AiProposalOperationResult.Conflict("customer_possible_duplicates");

            CoordinatedCreateResult createResult;
            try
            {
                createResult = await customers.CreateForAiProposalInTransactionAsync(
                    new CreateCustomerCommand(newCustomer.LegalName, newCustomer.TradeName, newCustomer.TaxIdentifier,
                        newCustomer.TaxCountryCode, newCustomer.Email, newCustomer.Phone, newCustomer.Website,
                        newCustomer.Notes, newCustomer.CommercialGroupId, null), ownerUserId, cancellationToken);
            }
            catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                await transaction.RollbackAsync(cancellationToken);
                return AiProposalOperationResult.Conflict("customer_fiscal_identity_conflict");
            }
            catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
            {
                await transaction.RollbackAsync(cancellationToken);
                return AiProposalOperationResult.Conflict("crm_reference_conflict");
            }
            if (createResult.Errors.Count > 0) return AiProposalOperationResult.Validation(createResult.Errors);
            actorCustomerId = createResult.Id!.Value;
            createdCustomerId = actorCustomerId;
        }

        var confirmationTime = timeProvider.GetUtcNow().UtcDateTime;

        var tz = TimeZoneInfo.FindSystemTimeZoneById(draft.TimeZoneId);
        var localStart = draft.Activity.ActivityDateLocal!.Value.ToDateTime(draft.Activity.ActivityTimeLocal!.Value, DateTimeKind.Unspecified);
        if (tz.IsInvalidTime(localStart) || tz.IsAmbiguousTime(localStart))
            return AiProposalOperationResult.Validation(Error("activity.activityTimeLocal", "The local time is ambiguous or does not exist in the selected time zone."));
        var startUtc = TimeZoneInfo.ConvertTimeToUtc(localStart, tz);
        DateTime? endUtc = null;
        if (draft.Activity.ActivityEndTimeLocal is { } activityEndTime)
        {
            var localEnd = draft.Activity.ActivityDateLocal.Value.ToDateTime(activityEndTime, DateTimeKind.Unspecified);
            if (tz.IsInvalidTime(localEnd) || tz.IsAmbiguousTime(localEnd))
                return AiProposalOperationResult.Validation(Error("activity.activityEndTimeLocal", "The local end time is ambiguous or does not exist in the selected time zone."));
            endUtc = TimeZoneInfo.ConvertTimeToUtc(localEnd, tz);
            if (endUtc < startUtc)
                return AiProposalOperationResult.Validation(Error("activity.activityEndTimeLocal", "The local end time must be the same as or later than the start time."));
        }
        try
        {
            var activityResult = await activities.CreateForAiProposalAsync(actorCustomerId,
                new ActivityService.CreateActivityCommand(draft.Activity.Title, Enum.Parse<ActivityType>(draft.Activity.Type!, false),
                    Enum.Parse<ActivityStatus>(draft.Activity.Status!, false), startUtc, endUtc, draft.Activity.Notes,
                    draft.Activity.Summary, draft.Activity.Location, draft.Activity.ResponsibleUserId, draft.Activity.ContactIds),
                ownerUserId, cancellationToken);
            if (activityResult.Id is not { } createdActivityId) return activityResult.Errors.Count > 0
                ? AiProposalOperationResult.Validation(activityResult.Errors)
                : AiProposalOperationResult.Conflict(activityResult.ConflictCode ?? "activity_reference_conflict");

            var createdCommitmentIds = new List<Guid>();
            var confirmedCommitmentSourceIds = new HashSet<Guid>();
            foreach (var item in draft.Commitments.Where(item => item.Selected))
            {
                var commitmentResult = await commitments.CreateForAiProposalAsync(
                    new CommitmentService.CreateCommitmentCommand(item.Description, Enum.Parse<CommitmentCategory>(item.Category, false),
                        item.AssignedUserId!.Value, item.DueDate, createdActivityId, actorCustomerId),
                    actorCustomerId, createdActivityId, ownerUserId, cancellationToken);
                if (commitmentResult.Id is not { } createdCommitmentId) return commitmentResult.Errors.Count > 0
                    ? AiProposalOperationResult.Validation(commitmentResult.Errors)
                    : AiProposalOperationResult.Conflict(commitmentResult.ConflictCode ?? "commitment_reference_conflict");
                createdCommitmentIds.Add(createdCommitmentId);
                confirmedCommitmentSourceIds.Add(item.ItemId);
            }

            var confirmedTemporalValues = draft.TemporalSuggestions.Select(item =>
            {
                if (item.Target == "ACTIVITY")
                {
                    var time = item.TemporalKind == "TIME_OF_DAY" && item.ProposedLocalTime is not null
                        ? item.TimeRole == "END" ? draft.Activity.ActivityEndTimeLocal
                            : item.TimeRole == "START" ? draft.Activity.ActivityTimeLocal : null
                        : null;
                    return new AiProposalConfirmedTemporalValue(item.SourceItemId, "ACTIVITY",
                        draft.Activity.ActivityDateLocal, time);
                }
                if (item.Target == "COMMITMENT" && item.TargetItemId is { } targetId && confirmedCommitmentSourceIds.Contains(targetId))
                {
                    var commitment = draft.Commitments.Single(value => value.ItemId == targetId);
                    return new AiProposalConfirmedTemporalValue(item.SourceItemId, "COMMITMENT", commitment.DueDate, null);
                }
                return null;
            }).Where(value => value is not null).Cast<AiProposalConfirmedTemporalValue>().ToArray();
            var receipt = new AiProposalConfirmationReceipt(createdActivityId, createdCommitmentIds,
                confirmationTime, ownerUserId, confirmedTemporalValues, createdCustomerId);
            proposal.Confirm(ownerUserId, idempotencyKey, fingerprint, JsonSerializer.Serialize(receipt, JsonOptions), confirmationTime);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new AiProposalOperationResult(proposal, false, null, [], receipt);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            return AiProposalOperationResult.Conflict("crm_reference_conflict");
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            await transaction.RollbackAsync(cancellationToken);
            return AiProposalOperationResult.Conflict("crm_reference_conflict");
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.CheckViolation })
        {
            await transaction.RollbackAsync(cancellationToken);
            return AiProposalOperationResult.Validation(Error("draft", "One or more CRM values no longer satisfy persistence rules."));
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            await transaction.RollbackAsync(cancellationToken);
            return AiProposalOperationResult.Conflict("customer_fiscal_identity_conflict");
        }
    }

    private async Task<AiProposal?> LockProposalAsync(Guid ownerUserId, Guid proposalId, CancellationToken cancellationToken) =>
        await db.AiProposals.FromSqlInterpolated($"SELECT * FROM \"dictatia\".\"AIProposals\" WHERE \"Id\" = {proposalId} AND \"OwnerUserId\" = {ownerUserId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);

    private async Task<AiProposalResponse> ToResponseAsync(AiProposal proposal, AiJob job, CancellationToken cancellationToken)
    {
        if (!TryReadSnapshot(job, out var snapshot)) throw new InvalidOperationException("Persisted proposal source result is no longer supported.");
        var draft = DeserializeDraft(proposal.DraftJson, proposal.ProposalSchemaVersion);
        var sourceItems = snapshot.Items.Select((item, index) => new AiProposalSourceItem(
            StableId(job.Id, index), item.Kind, item.Text, item.Evidence, item.Certainty, item.ClipId, item.Interpretation)).ToArray();
        var receipt = proposal.ConfirmationReceiptJson is null ? null : JsonSerializer.Deserialize<AiProposalConfirmationReceipt>(proposal.ConfirmationReceiptJson, JsonOptions);
        if (proposal.State == AiProposalStates.Confirmed && receipt?.ConfirmedTemporalValues is { } confirmedValues)
        {
            var confirmedBySource = confirmedValues.ToDictionary(value => value.SourceItemId);
            draft = draft with
            {
                TemporalSuggestions = draft.TemporalSuggestions.Select(item =>
                {
                    if (confirmedBySource.TryGetValue(item.SourceItemId, out var value))
                        return item with
                        {
                            Status = "USER_CONFIRMED",
                            ConfirmedDateLocal = value.ConfirmedDateLocal,
                            ConfirmedLocalTime = value.ConfirmedLocalTime
                        };
                    return item.Target == "COMMITMENT" ? item with { Status = "UNRESOLVED" } : item;
                }).ToArray()
            };
        }
        return new AiProposalResponse(proposal.Id, job.Id, job.PrivateNoteId, proposal.ProposalSchemaVersion,
            proposal.ResultSchemaVersion, proposal.ExtractionSchemaVersion, proposal.State, proposal.CreatedAtUtc,
            proposal.UpdatedAtUtc, proposal.DiscardedAtUtc, proposal.ConfirmedAtUtc, proposal.ConfirmedByUserId,
            sourceItems, draft, receipt);
    }

    private static AiProposalDraft BuildDraft(Guid jobId, AiProposalSourceSnapshot snapshot,
        IReadOnlyList<PrivateNoteClipCaptureTime> captureTimes, string timeZoneId, DateTimeOffset systemNowUtc)
    {
        var summary = snapshot.Summary.Trim();
        var title = BuildActivityTitle(snapshot, summary);
        var commitments = snapshot.Items.Select((item, index) => (item, id: StableId(jobId, index), index))
            .Where(value => snapshot.ExtractionSchemaVersion >= 3
                ? IsTeamCommitmentCandidate(value.item)
                : value.item.Kind is "PENDING_ACTION" or "COMMITMENT")
            .Select(value => new AiProposalCommitmentDraft(value.id, value.id, false, value.item.Text,
                snapshot.ExtractionSchemaVersion >= 3 && value.item.Interpretation?.CommitmentCategory is { } category
                    ? category
                    : InferCommitmentCategory(value.item), null, null)).ToArray();
        var temporal = new List<AiProposalTemporalSuggestion>();
        DateOnly? activityDate = null;
        DateOnly? explicitActivityDate = null;
        DateOnly? relativeActivityDate = null;
        Guid? explicitActivityDateClipId = null;
        Guid? relativeActivityDateClipId = null;
        var explicitActivityDateConflict = false;
        var relativeActivityDateConflict = false;
        string? relativeActivityDateSource = null;
        TimeOnly? activityTime = null;
        TimeOnly? activityEndTime = null;
        var activityTimeConflict = false;
        var activityEndTimeConflict = false;
        var relativeActivityDatePriority = -1;
        var commitmentDateConflicts = new HashSet<Guid>();
        var commitmentDatePriorities = new Dictionary<Guid, int>();
        var deferredCommitmentDates = new List<(AiProposalExtractedItem Item, Guid SourceId,
            AiTemporalInterpretation? Interpretation, Guid CommitmentItemId)>();
        string? activityDateSource = null;
        Guid? activityDateSourceClipId = null;
        var (activityType, activityStatus) = InferActivityTypeAndStatus(snapshot);
        // Recheck historical extraction links during new projection without rewriting source results.
        var safeSourceItems = AiExtractionSchemaValidator.NormalizeOptionalV3Semantics(snapshot.ExtractionSchemaVersion,
            snapshot.Items.Select(item => new AiExtractedCommercialItem(item.Kind, item.Text, item.Evidence,
                item.Certainty, item.ClipId, item.Interpretation)).ToArray())!;
        for (var index = 0; index < snapshot.Items.Count; index++)
        {
            var item = snapshot.Items[index];
            var embeddedTemporal = snapshot.ExtractionSchemaVersion >= 3 && item.Interpretation?.Temporal is not null &&
                IsEmbeddedTemporalSource(item.Kind);
            if (item.Kind is not ("DATE" or "FOLLOW_UP") && !embeddedTemporal) continue;
            var sourceId = StableId(jobId, index);
            var interpretation = safeSourceItems[index].Interpretation?.Temporal;
            var unsafeLink = interpretation?.Target == "UNRESOLVED" && item.Interpretation?.Temporal is not null;
            var (target, commitment) = snapshot.ExtractionSchemaVersion >= 3
                ? ResolveSemanticTarget(interpretation, index, item.ClipId, snapshot.Items, jobId, commitments, safeSourceItems)
                : DetermineTarget(item, commitments);
            if (target == "COMMITMENT" && commitment is not null)
            {
                deferredCommitmentDates.Add((item, sourceId, interpretation, commitment.ItemId));
                continue;
            }
            var resolution = snapshot.ExtractionSchemaVersion >= 3 && interpretation is not null
                ? AiProposalTemporalResolver.Resolve(item.Text, item.Evidence, item.Certainty,
                    item.ClipId, interpretation, timeZoneId, captureTimes, systemNowUtc)
                : AiProposalTemporalResolver.Resolve(item.Text, item.Evidence, item.Certainty,
                    item.ClipId, timeZoneId, captureTimes, systemNowUtc);
            var proposed = target is null ? null : resolution.Date;
            var timeOnlyReference = AiProposalTemporalResolver.IsTimeOnlyReference(item.Text);
            if (timeOnlyReference && interpretation is null) continue;
            temporal.Add(new AiProposalTemporalSuggestion(sourceId, item.Text, item.Evidence, item.Certainty,
                item.ClipId, target, commitment?.ItemId, proposed, resolution.Interpretation,
                resolution.BoundaryDate, proposed is null ? null : resolution.Basis,
                proposed is null ? "UNRESOLVED" : "PROPOSED", interpretation?.Kind,
                interpretation?.Constraint, interpretation?.TimeRole, interpretation?.RelativeAmount, interpretation?.RelativeUnit,
                interpretation?.Weekday, interpretation?.WeekdayQualifier, resolution.Time,
                WarningCode: unsafeLink ? "temporal_link_unresolved" : resolution.WarningCode,
                AlternativeDateLocal: resolution.AlternativeDateLocal, ReferenceDateLocal: resolution.ReferenceDateLocal,
                ContextualMonthYear: resolution.ContextualMonthYear, Confidence: resolution.Confidence,
                DateKind: resolution.DateKind, Explanation: resolution.Explanation, ReferenceSource: resolution.ReferenceSource,
                ExplanationMessages: resolution.ExplanationMessages));
            if (target == "ACTIVITY" && resolution.Time is not null && interpretation?.TimeRole is "START" or "END")
            {
                if (interpretation.TimeRole == "START" && !activityTimeConflict)
                {
                    if (activityTime is null) activityTime = resolution.Time;
                    else if (activityTime != resolution.Time) { activityTime = null; activityTimeConflict = true; }
                }
                else if (interpretation.TimeRole == "END" && !activityEndTimeConflict)
                {
                    if (activityEndTime is null) activityEndTime = resolution.Time;
                    else if (activityEndTime != resolution.Time) { activityEndTime = null; activityEndTimeConflict = true; }
                }
            }
            if (target == "ACTIVITY" && proposed is not null && (resolution.Interpretation == "EXACT" || resolution.DateKind == "APPROXIMATE"))
            {
                if (resolution.Basis is "EXPLICIT_ABSOLUTE" or "SAME_SENTENCE_YEAR_INHERITED")
                {
                    if (explicitActivityDate is null)
                    {
                        explicitActivityDate = proposed;
                        explicitActivityDateClipId = item.ClipId;
                    }
                    else if (explicitActivityDate != proposed) explicitActivityDateConflict = true;
                }
                else if (resolution.Basis is { } relativeBasis &&
                         (relativeBasis.StartsWith("CAPTURE_TIMESTAMP_", StringComparison.Ordinal) ||
                          relativeBasis.StartsWith("FILE_METADATA_", StringComparison.Ordinal) ||
                          relativeBasis.StartsWith("SYSTEM_TIMESTAMP_", StringComparison.Ordinal) || relativeBasis is "CONTEXTUAL_DATE" or "OPERATIONAL_CONVENTION"))
                {
                    var candidateSource = relativeBasis.StartsWith("FILE_METADATA_", StringComparison.Ordinal)
                        ? "FILE_METADATA_RELATIVE"
                        : relativeBasis.StartsWith("SYSTEM_TIMESTAMP_", StringComparison.Ordinal)
                            ? "SYSTEM_TIMESTAMP_RELATIVE" : "RELATIVE_RESOLVED";
                    var candidatePriority = RelativeDateSourcePriority(candidateSource);
                    if (relativeActivityDate is null)
                    {
                        relativeActivityDate = proposed;
                        relativeActivityDateSource = candidateSource;
                        relativeActivityDatePriority = candidatePriority;
                        relativeActivityDateClipId = item.ClipId;
                    }
                    else if (candidatePriority > relativeActivityDatePriority)
                    {
                        relativeActivityDate = proposed;
                        relativeActivityDateSource = candidateSource;
                        relativeActivityDatePriority = candidatePriority;
                        relativeActivityDateClipId = item.ClipId;
                        relativeActivityDateConflict = false;
                    }
                    else if (candidatePriority == relativeActivityDatePriority && relativeActivityDate != proposed)
                        relativeActivityDateConflict = true;
                }
                if (snapshot.ExtractionSchemaVersion < 3 && activityTime is null && TryParseActivityTimes(item.Evidence, item.Text, out var start, out var end))
                {
                    if (!activityTimeConflict)
                    {
                        if (activityTime is null) activityTime = start;
                        else if (activityTime != start) { activityTime = null; activityTimeConflict = true; }
                    }
                    if (end is not null && !activityEndTimeConflict)
                    {
                        if (activityEndTime is null) activityEndTime = end;
                        else if (activityEndTime != end) { activityEndTime = null; activityEndTimeConflict = true; }
                    }
                }
            }
        }

        if (!explicitActivityDateConflict && explicitActivityDate is { } absoluteDate)
        {
            activityDate = absoluteDate;
            activityDateSource = "EXPLICIT";
            activityDateSourceClipId = explicitActivityDateClipId;
        }
        else if (!explicitActivityDateConflict && !relativeActivityDateConflict && relativeActivityDate is { } relativeDate)
        {
            activityDate = relativeDate;
            activityDateSource = relativeActivityDateSource;
            activityDateSourceClipId = relativeActivityDateClipId;
        }

        var evidenceTimes = ActivityTimeCandidates(snapshot, jobId);
        ApplyEvidenceTime("START", evidenceTimes, activityTime, activityTimeConflict, out activityTime, out activityTimeConflict, temporal);
        ApplyEvidenceTime("END", evidenceTimes, activityEndTime, activityEndTimeConflict, out activityEndTime, out activityEndTimeConflict, temporal);
        var resolvedTimes = temporal.Where(item => item.ProposedLocalTime is not null && item.Target == "ACTIVITY").ToArray();
        temporal.RemoveAll(item => item.ProposedLocalTime is null && item.Target is null or "ACTIVITY" &&
            (item.TemporalKind == "TIME_OF_DAY" || AiProposalTemporalResolver.IsTimeOnlyReference(item.OriginalText)) &&
            item.TimeRole is not "DEADLINE" && resolvedTimes.Any(resolved => resolved.ClipId == item.ClipId &&
                AiProposalTemporalResolver.MatchesActivityTime(item.OriginalText, item.Evidence, resolved.TimeRole, resolved.ProposedLocalTime!.Value)));
        var duplicateTimes = temporal.Where(item => item.Target == "ACTIVITY" && item.ProposedLocalTime is not null)
            .GroupBy(item => (item.ClipId, item.TimeRole, item.ProposedLocalTime)).SelectMany(group => group.Skip(1)).ToHashSet();
        temporal.RemoveAll(duplicateTimes.Contains);

        if (activityDate is null &&
            TryGetActivityDateDefault(captureTimes, snapshot, timeZoneId, systemNowUtc,
                out var defaultDate, out var defaultSource, out var sourceClipId))
        {
            activityDate = defaultDate;
            activityDateSource = defaultSource;
            activityDateSourceClipId = sourceClipId;
        }

        foreach (var deferred in deferredCommitmentDates)
        {
            var resolution = snapshot.ExtractionSchemaVersion >= 3 && deferred.Interpretation is not null
                ? AiProposalTemporalResolver.Resolve(deferred.Item.Text, deferred.Item.Evidence, deferred.Item.Certainty,
                    deferred.Item.ClipId, deferred.Interpretation, timeZoneId, captureTimes, systemNowUtc, activityDate, activityDateSource)
                : AiProposalTemporalResolver.Resolve(deferred.Item.Text, deferred.Item.Evidence, deferred.Item.Certainty,
                    deferred.Item.ClipId, timeZoneId, captureTimes, systemNowUtc, activityDate, activityDateSource);
            var proposed = resolution.Date;
            if (deferred.Interpretation?.RelatedItemIndex is null && deferred.Item.Kind is "DATE" or "FOLLOW_UP" && proposed is not null)
                resolution = resolution.Explain("recovered_action_link", "The missing relationship was recovered from a unique source-backed action clause.") with
                {
                    Confidence = resolution.Confidence == "HIGH" ? "MEDIUM" : resolution.Confidence
                };
            temporal.Add(new AiProposalTemporalSuggestion(deferred.SourceId, deferred.Item.Text, deferred.Item.Evidence,
                deferred.Item.Certainty, deferred.Item.ClipId, "COMMITMENT", deferred.CommitmentItemId, proposed,
                resolution.Interpretation, resolution.BoundaryDate, proposed is null ? null : resolution.Basis,
                proposed is null ? "UNRESOLVED" : "PROPOSED", deferred.Interpretation?.Kind,
                deferred.Interpretation?.Constraint, deferred.Interpretation?.TimeRole,
                deferred.Interpretation?.RelativeAmount, deferred.Interpretation?.RelativeUnit,
                deferred.Interpretation?.Weekday, deferred.Interpretation?.WeekdayQualifier, resolution.Time,
                WarningCode: resolution.WarningCode, AlternativeDateLocal: resolution.AlternativeDateLocal,
                ReferenceDateLocal: resolution.ReferenceDateLocal, ContextualMonthYear: resolution.ContextualMonthYear,
                Confidence: resolution.Confidence, DateKind: resolution.DateKind, Explanation: resolution.Explanation,
                ReferenceSource: resolution.ReferenceSource, ExplanationMessages: resolution.ExplanationMessages));

            if (proposed is null) continue;
            var candidateIndex = Array.FindIndex(commitments, value => value.ItemId == deferred.CommitmentItemId);
            if (candidateIndex < 0) continue;
            var candidatePriority = CommitmentDatePriority(resolution.Basis);
            if (!commitmentDatePriorities.TryGetValue(deferred.CommitmentItemId, out var currentPriority))
            {
                commitments[candidateIndex] = commitments[candidateIndex] with { DueDate = proposed };
                commitmentDatePriorities[deferred.CommitmentItemId] = candidatePriority;
            }
            else if (candidatePriority > currentPriority)
            {
                commitments[candidateIndex] = commitments[candidateIndex] with { DueDate = proposed };
                commitmentDatePriorities[deferred.CommitmentItemId] = candidatePriority;
                commitmentDateConflicts.Remove(deferred.CommitmentItemId);
            }
            else if (candidatePriority == currentPriority && !commitmentDateConflicts.Contains(deferred.CommitmentItemId) &&
                     commitments[candidateIndex].DueDate != proposed)
            {
                // Keep a useful provisional value and disclose competing source candidates.
                for (var suggestionIndex = 0; suggestionIndex < temporal.Count; suggestionIndex++)
                    if (temporal[suggestionIndex].TargetItemId == deferred.CommitmentItemId)
                        temporal[suggestionIndex] = temporal[suggestionIndex] with
                        {
                            Confidence = "LOW",
                            WarningCode = "temporal_cue_conflict",
                            AlternativeDateLocal = proposed,
                            Explanation = "Different source references propose different dates. The first supported candidate is retained for human review.",
                            ExplanationMessages = [new("conflicting_commitment_dates")]
                        };
                commitmentDateConflicts.Add(deferred.CommitmentItemId);
            }
        }

        return new AiProposalDraft(timeZoneId,
            new AiProposalActivityDraft(null, title, activityType, activityStatus, activityDate, activityTime, activityEndTime,
                string.Join(Environment.NewLine, snapshot.KeyPoints), summary, null, null, [],
                "UNINITIALIZED", null, null, [],
                activityDate is null ? "UNINITIALIZED" : "AUTO_SUGGESTED",
                activityDateSource ?? (activityDate is null ? "UNRESOLVED" : "EXPLICIT"),
                activityDateSourceClipId, []), commitments, temporal);
    }

    private static bool TryGetActivityDateDefault(IReadOnlyList<PrivateNoteClipCaptureTime> captureTimes,
        AiProposalSourceSnapshot snapshot, string timeZoneId, DateTimeOffset systemNowUtc,
        out DateOnly date, out string source, out Guid? sourceClipId)
    {
        date = default;
        source = "SYSTEM_DATE_DEFAULT";
        sourceClipId = null;
        if (!AiProposalTemporalResolver.TryFindTimeZone(timeZoneId, out var timeZone)) return false;

        static (DateTimeOffset? Timestamp, string Source) BestClipReference(PrivateNoteClipCaptureTime? clip) =>
            clip?.ImportedFileModifiedAtUtc is { } modified ? (modified, "FILE_METADATA_HINT")
            : clip?.RecordedAtUtc is { } recorded ? (recorded, "RECORDING_DATE_DEFAULT")
            : clip?.UploadedAtUtc is { } uploaded ? (uploaded, "SYSTEM_DATE_DEFAULT")
            : (null, "SYSTEM_DATE_DEFAULT");

        DateOnly LocalDate(DateTimeOffset timestamp) =>
            DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(timestamp, timeZone).DateTime);

        bool TrySharedLocalDate(IEnumerable<DateTimeOffset?> timestamps, out DateOnly sharedDate)
        {
            var values = timestamps.ToArray();
            sharedDate = default;
            if (values.Length == 0 || values.Any(value => value is null)) return false;
            var dates = values.Select(value => LocalDate(value!.Value)).Distinct().ToArray();
            if (dates.Length != 1) return false;
            sharedDate = dates[0];
            return true;
        }

        (bool Found, DateOnly Date, string Source, Guid? ClipId) GetClipDate(PrivateNoteClipCaptureTime? clip)
        {
            var reference = BestClipReference(clip);
            if (reference.Timestamp is { } timestamp)
                return (true, LocalDate(timestamp), reference.Source, clip?.ClipId);
            return (false, default, "SYSTEM_DATE_DEFAULT", null);
        }

        var activityClipIds = snapshot.Items
            .Where(item => item.Kind is "ACTIVITY" or "VISIT_PURPOSE" || item.Interpretation?.ActivityType == "VISIT" || ActivityVisit.IsMatch(item.Evidence))
            .Select(item => item.ClipId).Distinct().ToArray();
        if (activityClipIds.Length == 1)
        {
            var activityClip = captureTimes.SingleOrDefault(item => item.ClipId == activityClipIds[0]);
            var clipDate = GetClipDate(activityClip);
            if (clipDate.Found)
            {
                date = clipDate.Date;
                source = clipDate.Source;
                sourceClipId = clipDate.ClipId;
                return true;
            }
        }
        else if (captureTimes.Count == 1)
        {
            var clipDate = GetClipDate(captureTimes[0]);
            if (clipDate.Found)
            {
                date = clipDate.Date;
                source = clipDate.Source;
                sourceClipId = clipDate.ClipId;
                return true;
            }
        }
        else if (captureTimes.Count > 1)
        {
            if (TrySharedLocalDate(captureTimes.Select(clip => clip.ImportedFileModifiedAtUtc), out var sharedFileDate))
            {
                date = sharedFileDate;
                source = "FILE_METADATA_HINT";
                return true;
            }
            if (TrySharedLocalDate(captureTimes.Select(clip => clip.RecordedAtUtc), out var sharedRecordingDate))
            {
                date = sharedRecordingDate;
                source = "RECORDING_DATE_DEFAULT";
                return true;
            }
            if (TrySharedLocalDate(captureTimes.Select(clip => clip.UploadedAtUtc), out var sharedUploadDate))
            {
                date = sharedUploadDate;
                source = "SYSTEM_DATE_DEFAULT";
                return true;
            }
        }

        date = LocalDate(systemNowUtc);
        source = "SYSTEM_DATE_DEFAULT";
        sourceClipId = null;
        return true;
    }

    private static int RelativeDateSourcePriority(string? source) => source switch
    {
        "FILE_METADATA_RELATIVE" => 3,
        "RELATIVE_RESOLVED" => 2,
        "SYSTEM_TIMESTAMP_RELATIVE" => 1,
        _ => 0
    };

    private static int CommitmentDatePriority(string? resolutionBasis) => resolutionBasis switch
    {
        "EXPLICIT_ABSOLUTE" or "SAME_SENTENCE_YEAR_INHERITED" => 3,
        "CONTEXTUAL_DATE" => 1,
        "ACTIVITY_DATE_RELATIVE" or "ACTIVITY_DATE_RELATIVE_DURATION" or "ACTIVITY_DATE_WEEKDAY" => 2,
        "CAPTURE_TIMESTAMP_RELATIVE" or "CAPTURE_TIMESTAMP_RELATIVE_DURATION" or "CAPTURE_TIMESTAMP_WEEKDAY" or
            "FILE_METADATA_RELATIVE" or "FILE_METADATA_RELATIVE_DURATION" or "FILE_METADATA_WEEKDAY" or
            "SYSTEM_TIMESTAMP_RELATIVE" or "SYSTEM_TIMESTAMP_RELATIVE_DURATION" or "SYSTEM_TIMESTAMP_WEEKDAY" => 1,
        _ => 0
    };

    private static bool IsTeamCommitmentCandidate(AiProposalExtractedItem item) =>
        AiTemporalLinkValidator.IsTeamActionCandidate(item.Kind, item.Certainty, item.Interpretation);

    private static (string? Target, AiProposalCommitmentDraft? Commitment) ResolveSemanticTarget(
        AiTemporalInterpretation? temporal,
        int sourceItemIndex,
        Guid sourceClipId,
        IReadOnlyList<AiProposalExtractedItem> items,
        Guid jobId,
        IReadOnlyList<AiProposalCommitmentDraft> commitments,
        IReadOnlyList<AiExtractedCommercialItem> sourceItems)
    {
        if (temporal is null || sourceItemIndex < 0 || sourceItemIndex >= items.Count) return (null, null);
        var index = temporal.RelatedItemIndex;
        if (index is null && IsTemporalTargetCompatibleWithSource(temporal.Target, items[sourceItemIndex].Kind))
            index = sourceItemIndex;
        if (index is null && temporal.Target is "COMMITMENT" or "FOLLOW_UP" && items[sourceItemIndex].Kind is "DATE" or "FOLLOW_UP")
        {
            var supported = items.Select((item, candidateIndex) => (item, candidateIndex))
                .Where(value => IsTeamCommitmentCandidate(value.item) && AiTemporalLinkValidator.SupportsRecoveredOwner(sourceItems, sourceItemIndex, value.candidateIndex))
                .Select(value => value.candidateIndex).ToArray();
            if (supported.Length == 1) index = supported[0];
        }
        if (index is not { } targetIndex || targetIndex < 0 || targetIndex >= items.Count ||
            items[targetIndex].ClipId != sourceClipId) return (null, null);
        var linked = items[targetIndex];
        if (temporal.Target == "ACTIVITY" && linked.Kind is "ACTIVITY" or "VISIT_PURPOSE" && linked.Interpretation is not null)
            return ("ACTIVITY", null);
        if (temporal.Target is "COMMITMENT" or "FOLLOW_UP" &&
            linked.Kind is "PENDING_ACTION" or "COMMITMENT" && IsTeamCommitmentCandidate(linked))
        {
            var sourceId = StableId(jobId, targetIndex);
            var commitment = commitments.SingleOrDefault(item => item.SourceItemId == sourceId);
            return commitment is null ? (null, null) : ("COMMITMENT", commitment);
        }
        return (null, null);
    }

    private static bool IsEmbeddedTemporalSource(string itemKind) =>
        itemKind is "ACTIVITY" or "VISIT_PURPOSE" or "PENDING_ACTION" or "COMMITMENT";

    private static bool IsTemporalTargetCompatibleWithSource(string target, string itemKind) =>
        (target == "ACTIVITY" && itemKind is ("ACTIVITY" or "VISIT_PURPOSE")) ||
        (target is ("COMMITMENT" or "FOLLOW_UP") && itemKind is ("PENDING_ACTION" or "COMMITMENT"));

    private static (string? Target, AiProposalCommitmentDraft? Commitment) DetermineTarget(
        AiProposalExtractedItem item, IReadOnlyList<AiProposalCommitmentDraft> commitments)
    {
        if (item.Certainty != "EXPLICIT" || !item.Evidence.Contains(item.Text, StringComparison.OrdinalIgnoreCase)) return (null, null);
        var sourceIndex = item.Evidence.IndexOf(item.Text, StringComparison.OrdinalIgnoreCase);
        var (context, contextSourceIndex) = GetTemporalContext(item.Evidence, sourceIndex, item.Text.Length);
        var activityDistance = GetActivityDistance(context, contextSourceIndex);
        var rankedCommitments = commitments.Select(candidate =>
        {
            var tokens = LexicalToken.Matches(candidate.Description).Select(match => match.Value)
                .Where(token => !ProposalStopWords.Contains(token)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var distances = tokens.SelectMany(token => FindTokenDistances(context, token, contextSourceIndex)).ToArray();
            return new
            {
                Candidate = candidate,
                Matches = distances.Length,
                Distance = distances.Length == 0 ? int.MaxValue : distances.Min()
            };
        }).Where(value => value.Matches > 0).OrderBy(value => value.Distance).ThenByDescending(value => value.Matches).ToArray();

        if (rankedCommitments.Length > 0)
        {
            var best = rankedCommitments[0];
            var tied = rankedCommitments.Length > 1 && rankedCommitments[1].Distance == best.Distance && rankedCommitments[1].Matches == best.Matches;
            if (tied) return (null, null);
            return activityDistance < best.Distance ? ("ACTIVITY", null) : ("COMMITMENT", best.Candidate);
        }
        return activityDistance == int.MaxValue ? (null, null) : ("ACTIVITY", null);
    }

    private static (string Context, int SourceIndex) GetTemporalContext(string evidence, int sourceIndex, int phraseLength)
    {
        var boundaries = new[] { '.', ';', '?', '!' };
        var previous = evidence.LastIndexOfAny(boundaries, Math.Max(0, sourceIndex - 1));
        var start = previous < 0 ? 0 : previous + 1;
        var nextSearch = Math.Min(evidence.Length, sourceIndex + phraseLength);
        var next = nextSearch < evidence.Length ? evidence.IndexOfAny(boundaries, nextSearch) : -1;
        var end = next < 0 ? evidence.Length : next;
        if (end - start > 240)
        {
            start = Math.Max(start, sourceIndex - 120);
            end = Math.Min(end, sourceIndex + phraseLength + 120);
        }
        return (evidence[start..end], sourceIndex - start);
    }

    private static int GetActivityDistance(string evidence, int sourceIndex)
    {
        if (sourceIndex < 0) return int.MaxValue;
        var nearest = int.MaxValue;
        foreach (var pattern in new[] { ActivityVisit, ActivityCall, ActivityMeeting })
            foreach (Match match in pattern.Matches(evidence))
                nearest = Math.Min(nearest, Math.Abs(match.Index - sourceIndex));
        return nearest;
    }

    private static IEnumerable<int> FindTokenDistances(string text, string token, int sourceIndex)
    {
        if (sourceIndex < 0) yield break;
        var pattern = new Regex($@"\b{Regex.Escape(token)}\p{{L}}*\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        foreach (Match match in pattern.Matches(text)) yield return Math.Abs(match.Index - sourceIndex);
    }

    private static (AiProposalExtractedItem Item, Guid SourceId, string Evidence, AiProposalActivityTimeSuggestion Suggestion)[] ActivityTimeCandidates(AiProposalSourceSnapshot snapshot, Guid jobId)
    {
        var activityItems = snapshot.Items.Select((item, index) => (item, sourceId: StableId(jobId, index)))
            .Where(value => value.item.Kind is "ACTIVITY" or "VISIT_PURPOSE" && value.item.Certainty is "EXPLICIT" or "INFERRED")
            .ToArray();
        var timeEvidenceSources = activityItems
            .Select(value => (Item: value.item, SourceId: value.sourceId, Evidence: value.item.Evidence)).ToList();
        foreach (var activityClip in activityItems.GroupBy(value => value.item.ClipId))
        {
            var transcript = snapshot.Transcriptions.SingleOrDefault(value => value.ClipId == activityClip.Key);
            if (transcript is null) continue;
            var source = activityClip.First();
            timeEvidenceSources.Add((source.item, source.sourceId, transcript.Transcript));
        }
        var evidenceTimes = timeEvidenceSources.SelectMany(source => AiProposalTemporalResolver.ExtractActivityTimes(source.Evidence)
            .Select(suggestion => (source.Item, source.SourceId, source.Evidence, suggestion))).ToArray();
        return evidenceTimes;
    }

    private static void ApplyEvidenceTime(string role,
        IReadOnlyList<(AiProposalExtractedItem Item, Guid SourceId, string Evidence, AiProposalActivityTimeSuggestion Suggestion)> candidates,
        TimeOnly? current, bool conflict, out TimeOnly? result, out bool resultConflict,
        ICollection<AiProposalTemporalSuggestion> temporal)
    {
        result = current;
        resultConflict = conflict;
        if (current is not null || conflict) return;
        var matching = candidates.Where(value => value.Suggestion.Role == role).ToArray();
        var distinctTimes = matching.Select(value => value.Suggestion.Time).Distinct().ToArray();
        if (distinctTimes.Length != 1 || matching.Length == 0) return;
        var selected = matching[0];
        result = distinctTimes[0];
        temporal.Add(new AiProposalTemporalSuggestion(StableId(selected.SourceId, role == "START" ? 100 : 101), selected.Suggestion.OriginalText,
            selected.Suggestion.Evidence, "EXPLICIT", selected.Item.ClipId, "ACTIVITY", null, null,
            "TIME_OF_DAY", null, selected.Suggestion.Basis, "PROPOSED", "TIME_OF_DAY", "EXACT", role,
            null, null, null, null, selected.Suggestion.Time,
            Confidence: selected.Suggestion.Basis.Contains("INFERRED", StringComparison.Ordinal) || selected.Suggestion.OriginalText.StartsWith("sobre", StringComparison.OrdinalIgnoreCase) ? "MEDIUM" : "HIGH",
            DateKind: selected.Suggestion.OriginalText.StartsWith("sobre", StringComparison.OrdinalIgnoreCase) ? "APPROXIMATE" : "CALCULATED",
            Explanation: "Recovered from explicit start/end wording in the source transcript.",
            ExplanationMessages: [new("explicit_start_end")]));
    }

    private static (string? Type, string? Status) InferActivityTypeAndStatus(AiProposalSourceSnapshot snapshot)
    {
        if (snapshot.ExtractionSchemaVersion >= 3)
        {
            var activityItems = snapshot.Items
                .Where(item => item.Kind is "ACTIVITY" or "VISIT_PURPOSE" && item.Certainty is "EXPLICIT" or "INFERRED")
                .ToArray();
            var interpretations = activityItems.Select(item => item.Interpretation).Where(value => value is not null).ToArray();
            var semanticTypes = interpretations.Select(value => value!.ActivityType).Where(value => value is not null)
                .Distinct(StringComparer.Ordinal).ToArray();
            var semanticStatuses = interpretations.Select(value => value!.ActivityStatus).Where(value => value is not null)
                .Distinct(StringComparer.Ordinal).ToArray();
            var activityClipIds = activityItems.Select(item => item.ClipId).ToHashSet();
            var lexical = InferActivityFromEvidence(activityItems.Select(item => item.Evidence)
                .Concat(snapshot.Transcriptions.Where(value => activityClipIds.Contains(value.ClipId)).Select(value => value.Transcript)));
            return (
                semanticTypes.Length == 1 ? semanticTypes[0] : semanticTypes.Length > 1 ? null : lexical.Type,
                semanticStatuses.Length == 1 ? semanticStatuses[0] : semanticStatuses.Length > 1 ? null : lexical.Status);
        }

        var items = snapshot.Items;
        var supportedEvidence = items.Where(item => (item.Kind is "ACTIVITY" or "VISIT_PURPOSE" or "DATE") &&
            item.Certainty == "EXPLICIT" && item.Evidence.Contains(item.Text, StringComparison.OrdinalIgnoreCase))
            .Select(item => item.Evidence).Distinct(StringComparer.Ordinal).ToArray();
        var types = new List<string>();
        if (supportedEvidence.Any(evidence => ActivityVisit.IsMatch(evidence))) types.Add("VISIT");
        if (supportedEvidence.Any(evidence => ActivityCall.IsMatch(evidence))) types.Add("CALL");
        if (supportedEvidence.Any(evidence => Regex.IsMatch(evidence, @"\b(email|correo electr[oó]nico|mensaje|message)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)))
            types.Add(supportedEvidence.Any(evidence => Regex.IsMatch(evidence, @"\b(email|correo electr[oó]nico)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) ? "EMAIL" : "MESSAGE");
        if (!types.Contains("VISIT") && supportedEvidence.Any(evidence => ActivityMeeting.IsMatch(evidence))) types.Add("MEETING");
        var type = types.Distinct(StringComparer.Ordinal).Count() == 1 ? types[0] : null;
        var allEvidence = string.Join(" ", supportedEvidence);
        var completed = CompletedActivity.IsMatch(allEvidence);
        var planned = PlannedActivity.IsMatch(allEvidence);
        var status = completed == planned ? null : completed ? "COMPLETED" : "PLANNED";
        return (type, status);
    }

    private static string? UniqueValue(IEnumerable<string?> values)
    {
        var distinct = values.Where(value => value is not null).Distinct(StringComparer.Ordinal).Take(2).ToArray();
        return distinct.Length == 1 ? distinct[0] : null;
    }

    private static (string? Type, string? Status) InferActivityFromEvidence(IEnumerable<string> evidence)
    {
        var supportedEvidence = evidence.Distinct(StringComparer.Ordinal).ToArray();
        var types = new List<string>();
        if (supportedEvidence.Any(ActivityVisit.IsMatch)) types.Add("VISIT");
        if (supportedEvidence.Any(ActivityCall.IsMatch)) types.Add("CALL");
        if (supportedEvidence.Any(value => Regex.IsMatch(value,
            @"\b(email|correo electr[o\u00f3]nico|mensaje|message)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)))
            types.Add(supportedEvidence.Any(value => Regex.IsMatch(value,
                @"\b(email|correo electr[o\u00f3]nico)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) ? "EMAIL" : "MESSAGE");
        if (!types.Contains("VISIT") && supportedEvidence.Any(ActivityMeeting.IsMatch)) types.Add("MEETING");
        var type = types.Distinct(StringComparer.Ordinal).Count() == 1 ? types[0] : null;
        var allEvidence = string.Join(" ", supportedEvidence);
        var completed = CompletedActivity.IsMatch(allEvidence) || CompletedVisitPhrase.IsMatch(allEvidence);
        var planned = PlannedActivity.IsMatch(allEvidence);
        var status = completed == planned ? null : completed ? "COMPLETED" : "PLANNED";
        return (type, status);
    }

    private static string BuildActivityTitle(AiProposalSourceSnapshot snapshot, string summary)
    {
        var name = snapshot.Items.FirstOrDefault(item => item.Kind == "CUSTOMER_MENTION" && item.Certainty == "EXPLICIT" &&
            item.Text.Length is > 1 and <= 120 && item.Evidence.Contains(item.Text, StringComparison.OrdinalIgnoreCase))?.Text.Trim();
        var activity = snapshot.Items.FirstOrDefault(item => (item.Kind is "ACTIVITY" or "VISIT_PURPOSE") && item.Certainty == "EXPLICIT" &&
            item.Evidence.Contains(item.Text, StringComparison.OrdinalIgnoreCase));
        var context = activity?.Evidence ?? activity?.Text ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(name) && ActivityVisit.IsMatch(context))
        {
            var title = Regex.IsMatch(context, @"\b(visita|visité|visita comercial)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
                ? $"Visita comercial a {name}"
                : $"Visit to {name}";
            return title.Length <= 200 ? title : title[..200].TrimEnd();
        }
        if (activity is not null && activity.Text.Length is > 0 and <= 200) return activity.Text.Trim();
        return summary.Length <= 200 ? summary : summary[..200].TrimEnd();
    }

    private static string InferCommitmentCategory(AiProposalExtractedItem item)
    {
        if (Regex.IsMatch(item.Text, @"\b(enviar|entregar|remitir|preparar|elaborar|presentar|send|deliver|prepare)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return "DELIVERABLE";
        if (Regex.IsMatch(item.Text, @"\b(seguir|hacer seguimiento|llamar|consultar|confirmar|follow.?up|check)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return "FOLLOW_UP";
        if (Regex.IsMatch(item.Evidence, @"\b(me encargar[eé]|lo revisar[eé]|preparar[eé]|llamar[eé]|consultar[eé]|I will|we will)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return "TASK";
        return "OTHER";
    }

    private static bool TryParseActivityTimes(string evidence, string dateText, out TimeOnly start, out TimeOnly? end)
    {
        start = default;
        end = null;
        var dateIndex = evidence.IndexOf(dateText, StringComparison.OrdinalIgnoreCase);
        if (dateIndex < 0) return false;
        var times = new List<(int Index, TimeOnly Value)>();
        foreach (Match match in NumericTime.Matches(evidence))
        {
            if (Math.Abs(match.Index - dateIndex) > 160 || !int.TryParse(match.Groups["hour"].Value, out var hour) ||
                !int.TryParse(match.Groups["minute"].Value, out var minute)) continue;
            times.Add((match.Index, new TimeOnly(hour, minute)));
        }
        var wordHours = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["una"] = 1,
            ["un"] = 1,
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
        foreach (Match match in SpokenTime.Matches(evidence))
        {
            if (Math.Abs(match.Index - dateIndex) > 160 || !wordHours.TryGetValue(match.Groups["hour"].Value, out var hour)) continue;
            var period = match.Groups["period"].Value.ToLowerInvariant();
            if (period == "tarde" && hour is > 0 and < 12) hour += 12;
            if (period == "noche") hour = hour == 12 ? 0 : hour >= 7 ? hour + 12 : hour;
            var minute = match.Groups["fraction"].Value.ToLowerInvariant() switch { "media" => 30, "cuarto" => 15, _ => 0 };
            times.Add((match.Index, new TimeOnly(hour == 24 ? 0 : hour, minute)));
        }
        var ordered = times.OrderBy(value => value.Index).Select(value => value.Value).Distinct().Take(2).ToArray();
        if (ordered.Length == 0) return false;
        start = ordered[0];
        if (ordered.Length > 1 && ordered[1] >= start) end = ordered[1];
        return true;
    }

    private static bool TryReadSnapshot(AiJob job, out AiProposalSourceSnapshot snapshot)
    {
        snapshot = default!;
        try
        {
            using var document = JsonDocument.Parse(job.ResultJson!);
            var root = document.RootElement;
            var schema = root.GetProperty("schemaVersion").GetInt32();
            if (root.GetProperty("status").GetString() != "COMPLETED") return false;
            if (schema is 2 or 3)
            {
                var source = root.GetProperty("source");
                if (source.GetProperty("privateNoteId").GetGuid() != job.PrivateNoteId ||
                    !source.GetProperty("clipIds").EnumerateArray().Select(value => value.GetGuid()).SequenceEqual(job.SourceClipIds) ||
                    !AiJobSourceFingerprint.Matches(source.GetProperty("sourceFingerprint").GetString(), job.SourceFingerprint)) return false;
                var extraction = root.GetProperty("extraction");
                if (extraction.ValueKind != JsonValueKind.Object) return false;
                var transcriptions = root.GetProperty("transcriptions").Deserialize<AiJobClipTranscript[]>(JsonOptions) ?? [];
                if (transcriptions.Length != job.SourceClipIds.Length || transcriptions.Any(item => item is null || item.Transcript is null) ||
                    !job.SourceClipIds.SequenceEqual(transcriptions.Select(item => item.ClipId))) return false;
                var extractionSchema = extraction.GetProperty("schemaVersion").GetInt32();
                if (extractionSchema is not (1 or 2 or 3)) return false;
                var summary = extraction.GetProperty("summary").GetString() ?? "";
                var keyPoints = extraction.GetProperty("keyPoints").Deserialize<string[]>(JsonOptions) ?? [];
                if (string.IsNullOrWhiteSpace(summary) || summary.Length > 4_000 || keyPoints.Length > 50 || keyPoints.Any(point => string.IsNullOrWhiteSpace(point) || point.Length > 2_000)) return false;
                var items = extractionSchema >= 2 ? extraction.GetProperty("items").Deserialize<AiExtractedCommercialItem[]>(JsonOptions) ?? [] : [];
                if (items.Any(item => item is null || !SupportedKinds.Contains(item.Kind)) ||
                    !AiExtractionSchemaValidator.IsValidItems(extractionSchema, items, transcriptions)) return false;
                snapshot = new AiProposalSourceSnapshot(schema, 2, extraction.GetProperty("summary").GetString() ?? "",
                    keyPoints,
                    items.Select(item => new AiProposalExtractedItem(item.Kind, item.Text, item.Evidence, item.Certainty, item.ClipId, item.Interpretation)).ToArray(), transcriptions);
                snapshot = snapshot with { ExtractionSchemaVersion = extractionSchema };
                return !string.IsNullOrWhiteSpace(snapshot.Summary);
            }
            if (schema == 1)
            {
                var source = root.GetProperty("source");
                if (source.GetProperty("privateNoteId").GetGuid() != job.PrivateNoteId ||
                    !source.GetProperty("clipIds").EnumerateArray().Select(value => value.GetGuid()).SequenceEqual(job.SourceClipIds)) return false;
                var extraction = root.GetProperty("extraction");
                var transcript = root.GetProperty("transcript").GetString() ?? "";
                var summary = extraction.GetProperty("summary").GetString() ?? "";
                var keyPoints = extraction.GetProperty("keyPoints").Deserialize<string[]>(JsonOptions) ?? [];
                if (string.IsNullOrWhiteSpace(summary) || summary.Length > 4_000 || keyPoints.Length > 50 || keyPoints.Any(point => string.IsNullOrWhiteSpace(point) || point.Length > 2_000)) return false;
                snapshot = new AiProposalSourceSnapshot(1, 1, summary, keyPoints, [],
                    [new AiJobClipTranscript(job.SourceClipIds[0], transcript, "legacy", "legacy")]);
                return true;
            }
            return false;
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or NullReferenceException or IndexOutOfRangeException)
        {
            return false;
        }
    }

    private static bool TryMergeDraft(string currentJson, int currentSchemaVersion, JsonObject patch,
        out AiProposalDraft? draft, out Dictionary<string, string[]> errors)
    {
        errors = [];
        draft = null;
        var allowed = new HashSet<string>(["timeZoneId", "activity", "commitments", "temporalMappings"], StringComparer.Ordinal);
        if (patch.Any(value => !allowed.Contains(value.Key))) { errors["draft"] = ["The patch contains unsupported fields."]; return false; }
        if (patch.ContainsKey("activity") && patch["activity"] is not JsonObject ||
            patch.ContainsKey("commitments") && patch["commitments"] is not JsonArray ||
            patch.ContainsKey("temporalMappings") && patch["temporalMappings"] is not JsonArray)
        {
            errors["draft"] = ["Activity, commitments and temporalMappings must use their documented object or array shapes."];
            return false;
        }
        try
        {
            var current = NormalizeStoredDraft(currentJson, currentSchemaVersion);
            if (patch["timeZoneId"] is { } zone) current["timeZoneId"] = zone.DeepClone();
            if (patch["activity"] is JsonObject activityPatch)
            {
                var activity = current["activity"]!.AsObject();
                var dateChanged = activityPatch.TryGetPropertyValue("activityDateLocal", out var incomingDate) &&
                    !JsonNode.DeepEquals(activity["activityDateLocal"], incomingDate);
                foreach (var (key, value) in activityPatch)
                {
                    if (key == "newCustomer" && value is JsonObject newCustomerPatch && activity["newCustomer"] is JsonObject existingNewCustomer)
                    {
                        foreach (var (customerKey, customerValue) in newCustomerPatch)
                            existingNewCustomer[customerKey] = customerValue?.DeepClone();
                    }
                    else activity[key] = value?.DeepClone();
                }
                if (dateChanged && !activityPatch.ContainsKey("activityDateState"))
                {
                    activity["activityDateState"] = incomingDate is null ? "USER_DISMISSED" : "USER_EDITED";
                    activity["activityDateSource"] = incomingDate is null ? "UNRESOLVED" : "MANUAL";
                    activity["activityDateSourceClipId"] = null;
                }
            }
            if (patch["commitments"] is { } items) current["commitments"] = items.DeepClone();
            if (patch["temporalMappings"] is JsonArray mappings)
            {
                var suggestions = current["temporalSuggestions"]!.AsArray();
                var mappedSourceIds = new HashSet<Guid>();
                foreach (var mappingNode in mappings)
                {
                    var mapping = mappingNode?.AsObject() ?? throw new JsonException();
                    if (mapping.Count != 3 || mapping["sourceItemId"] is null || !mapping.ContainsKey("target") || !mapping.ContainsKey("targetItemId")) throw new JsonException();
                    var sourceId = mapping["sourceItemId"]!.GetValue<Guid>();
                    if (!mappedSourceIds.Add(sourceId)) throw new JsonException();
                    var suggestion = suggestions.SingleOrDefault(item => item?["sourceItemId"]?.GetValue<Guid>() == sourceId)?.AsObject();
                    if (suggestion is null) throw new JsonException();
                    suggestion["target"] = mapping["target"]?.DeepClone();
                    suggestion["targetItemId"] = mapping["targetItemId"]?.DeepClone();
                }
            }
            RefreshTemporalReviewState(current);
            draft = current.Deserialize<AiProposalDraft>(JsonOptions);
            return draft is not null;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentException)
        {
            errors["draft"] = ["The draft patch is malformed or contains unsupported values."];
            return false;
        }
    }

    private static void RefreshTemporalReviewState(JsonObject draft)
    {
        foreach (var node in draft["temporalSuggestions"]!.AsArray())
        {
            var suggestion = node!.AsObject();
            suggestion["status"] = (suggestion["proposedDateLocal"] is not null || suggestion["proposedLocalTime"] is not null) && suggestion["target"] is not null
                ? "PROPOSED" : "UNRESOLVED";
        }
    }

    private static bool ValidateDraft(AiProposalDraft draft, AiProposal proposal, AiProposalSourceSnapshot snapshot,
        out Dictionary<string, string[]> errors, bool requireConfirmation = false)
    {
        errors = [];
        if (draft.Activity is null || draft.Commitments is null || draft.TemporalSuggestions is null)
        {
            errors["draft"] = ["Activity, commitments and temporal suggestions are required."];
            return false;
        }
        if (draft.Commitments.Any(item => item is null) || draft.TemporalSuggestions.Any(item => item is null))
        {
            errors["draft"] = ["Proposal collections cannot contain null items."];
            return false;
        }
        if (!IsValidTimeZone(draft.TimeZoneId)) errors["timeZoneId"] = ["A supported IANA time zone is required."];
        var activity = draft.Activity;
        var validCustomerStates = new HashSet<string>(["UNINITIALIZED", "AUTO_SUGGESTED", "USER_SELECTED", "USER_DISMISSED",
            "AUTO_NEW_CUSTOMER_DRAFT", "USER_EDITED_NEW_CUSTOMER_DRAFT", "USER_CONFIRMED_DISTINCT", "LEGACY_UNRESOLVED"], StringComparer.Ordinal);
        var validDateStates = new HashSet<string>(["UNINITIALIZED", "AUTO_SUGGESTED", "USER_EDITED", "USER_DISMISSED", "LEGACY_UNRESOLVED"], StringComparer.Ordinal);
        var validDateSources = new HashSet<string?>([null, "EXPLICIT", "RELATIVE_RESOLVED", "FILE_METADATA_RELATIVE", "RECORDING_DATE_DEFAULT", "FILE_METADATA_HINT", "SYSTEM_TIMESTAMP_RELATIVE", "SYSTEM_DATE_DEFAULT", "MANUAL", "UNRESOLVED"], StringComparer.Ordinal);
        if (!validCustomerStates.Contains(activity.CustomerDecisionState) || !validDateStates.Contains(activity.ActivityDateState) ||
            !validDateSources.Contains(activity.ActivityDateSource))
            errors["activity"] = ["Customer and date decision metadata is invalid."];
        if (string.IsNullOrWhiteSpace(activity.Title) || activity.Title.Length > 200) errors["activity.title"] = ["Title is required and must not exceed 200 characters."];
        if ((activity.Type is not null && (!Enum.TryParse<ActivityType>(activity.Type, false, out var activityType) || !Enum.IsDefined(activityType))) ||
            (activity.Status is not null && (!Enum.TryParse<ActivityStatus>(activity.Status, false, out var activityStatus) || !Enum.IsDefined(activityStatus))) ||
            (requireConfirmation && (activity.Type is null || activity.Status is null)))
            errors["activity.type"] = ["Select a valid Activity type and status before confirmation."];
        if (activity.Notes?.Length > 20_000 || activity.Summary?.Length > 2_000 || activity.Location?.Length > 500) errors["activity"] = ["Activity text exceeds its supported length."];
        if (activity.CustomerId == Guid.Empty || activity.ResponsibleUserId == Guid.Empty) errors["activity"] = ["Activity reference IDs must be valid UUIDs or null."];
        if (activity.CustomerId is not null && activity.NewCustomer is not null ||
            activity.SuggestedCustomerId == Guid.Empty || activity.AcknowledgedDuplicateIds is null ||
            activity.AcknowledgedDuplicateIds.Count > 10 || activity.AcknowledgedDuplicateIds.Any(id => id == Guid.Empty) ||
            activity.AcknowledgedDuplicateIds.Distinct().Count() != activity.AcknowledgedDuplicateIds.Count)
            errors["activity.customer"] = ["Select one valid Customer choice and at most ten unique duplicate acknowledgements."];
        if (activity.NewCustomer is { } customerDraft &&
            (customerDraft.LegalName is null || customerDraft.LegalName.Length > 100 || customerDraft.TradeName?.Length > 100 ||
             customerDraft.TaxIdentifier?.Length > 20 || customerDraft.TaxCountryCode is null || customerDraft.TaxCountryCode.Length != 2 ||
             customerDraft.Email?.Length > 254 || customerDraft.Phone?.Length > 32 || customerDraft.Website?.Length > 255 || customerDraft.Notes?.Length > 4_000 ||
             customerDraft.CommercialGroupId == Guid.Empty))
            errors["activity.newCustomer"] = ["New Customer draft values exceed supported lengths or formats."];
        if (activity.ActivityDateSourceClipId is { } sourceClipId && !snapshot.Transcriptions.Any(item => item.ClipId == sourceClipId))
            errors["activity.activityDateSourceClipId"] = ["Date provenance must refer to a clip in this source job."];
        if (activity.ContactIds is null || activity.ContactIds.Count > 100 || activity.ContactIds.Distinct().Count() != activity.ContactIds.Count || activity.ContactIds.Any(id => id == Guid.Empty)) errors["activity.contactIds"] = ["Contact IDs must be valid, unique and bounded."];
        var contactMentionItems = snapshot.Items.Select((item, index) => (item, sourceId: StableId(proposal.AiJobId, index)))
            .Where(value => value.item.Kind == "CONTACT_MENTION").ToDictionary(value => value.sourceId, value => value.item.Text);
        if (activity.ContactResolutions is null || activity.ContactResolutions.Count > 50 ||
            activity.ContactResolutions.Select(item => item.SourceItemId).Distinct().Count() != activity.ContactResolutions.Count ||
            activity.ContactResolutions.Any(item => !contactMentionItems.TryGetValue(item.SourceItemId, out var mention) || mention != item.Mention ||
                string.IsNullOrWhiteSpace(item.Mention) || item.Mention.Length > 300 || item.ContactId == Guid.Empty ||
                item.ContactId is { } contactId && activity.ContactIds?.Contains(contactId) != true ||
                item.State is not ("UNINITIALIZED" or "AUTO_SUGGESTED" or "USER_SELECTED" or "USER_DISMISSED")))
            errors["activity.contactResolutions"] = ["Contact suggestions must preserve their source mention and selected Customer scope."];
        if (draft.Commitments.Count > 50 || draft.TemporalSuggestions.Count > 50) errors["commitments"] = ["Proposal items exceed the supported limit."];
        var sourceIds = snapshot.Items.Select((_, index) => StableId(proposal.AiJobId, index)).ToHashSet();
        var expectedCommitments = snapshot.Items.Select((item, index) => (item, id: StableId(proposal.AiJobId, index)))
            .Where(value => value.item.Kind is "PENDING_ACTION" or "COMMITMENT").Select(value => value.id).ToHashSet();
        if (draft.Commitments.Any(item => !expectedCommitments.Contains(item.ItemId) || item.SourceItemId != item.ItemId) ||
            draft.Commitments.Select(item => item.ItemId).Distinct().Count() != draft.Commitments.Count) errors["commitments"] = ["Commitments must refer to unique source items from this proposal."];
        var temporalSourceById = snapshot.Items.Select((item, index) => (item, id: StableId(proposal.AiJobId, index)))
            .Where(value => value.item.Kind is "DATE" or "FOLLOW_UP" ||
                snapshot.ExtractionSchemaVersion >= 3 && value.item.Interpretation?.Temporal is not null &&
                IsEmbeddedTemporalSource(value.item.Kind))
            .ToDictionary(value => value.id, value => value.item);
        foreach (var candidate in ActivityTimeCandidates(snapshot, proposal.AiJobId))
            temporalSourceById.TryAdd(StableId(candidate.SourceId, candidate.Suggestion.Role == "START" ? 100 : 101),
                new AiProposalExtractedItem("DATE", candidate.Suggestion.OriginalText, candidate.Suggestion.Evidence, "EXPLICIT", candidate.Item.ClipId));
        var commitmentIds = draft.Commitments.Select(item => item.ItemId).ToHashSet();
        if (draft.TemporalSuggestions.Any(item => !temporalSourceById.TryGetValue(item.SourceItemId, out var source) ||
            item.ClipId != source?.ClipId || item.Certainty != source?.Certainty || item.Evidence != source?.Evidence || item.OriginalText != source?.Text ||
            item.Target is not (null or "ACTIVITY" or "COMMITMENT") ||
            item.Target == "ACTIVITY" && item.TargetItemId is not null ||
            item.Target == "COMMITMENT" && (item.TargetItemId is null || !commitmentIds.Contains(item.TargetItemId.Value)) ||
            item.Target is null && item.TargetItemId is not null ||
            item.Interpretation is not ("EXACT" or "BEFORE" or "ON_OR_BEFORE" or "AFTER" or "ON_OR_AFTER" or "APPROXIMATE_PERIOD" or "UNRESOLVED" or "TIME_OF_DAY" or "DATE_RANGE") ||
            (item.Interpretation is "BEFORE" or "ON_OR_BEFORE" or "AFTER" or "ON_OR_AFTER") != (item.BoundaryDateLocal is not null) ||
            item.Status is not ("UNRESOLVED" or "PROPOSED" or "USER_CONFIRMED") ||
            item.ResolutionBasis is not (null or "EXPLICIT_ABSOLUTE" or "SAME_SENTENCE_YEAR_INHERITED" or "CAPTURE_TIMESTAMP_RELATIVE" or "CAPTURE_TIMESTAMP_RELATIVE_DURATION" or "CAPTURE_TIMESTAMP_WEEKDAY" or "FILE_METADATA_RELATIVE" or "FILE_METADATA_RELATIVE_DURATION" or "FILE_METADATA_WEEKDAY" or "SYSTEM_TIMESTAMP_RELATIVE" or "SYSTEM_TIMESTAMP_RELATIVE_DURATION" or "SYSTEM_TIMESTAMP_WEEKDAY" or "ACTIVITY_DATE_RELATIVE" or "ACTIVITY_DATE_RELATIVE_DURATION" or "ACTIVITY_DATE_WEEKDAY" or "CONTEXTUAL_DATE" or "OPERATIONAL_CONVENTION" or "SAME_ACTIVITY_PERIOD_INFERRED" or "EXPLICIT_TIME" or "EXPLICIT_RANGE") ||
            item.TemporalKind is not (null or "ABSOLUTE_DATE" or "RELATIVE_DAY" or "RELATIVE_DURATION" or "WEEKDAY" or "APPROXIMATE_PERIOD" or "TIME_OF_DAY" or "DATE_RANGE") ||
            item.Constraint is not (null or "EXACT" or "BEFORE" or "ON_OR_BEFORE" or "AFTER" or "ON_OR_AFTER" or "APPROXIMATE" or "RANGE" or "NOT_APPLICABLE") ||
            item.TimeRole is not (null or "START" or "END" or "DEADLINE" or "UNSPECIFIED" or "NOT_APPLICABLE") ||
            item.RelativeAmount is < 1 or > 10000 || item.RelativeUnit is not (null or "MINUTE" or "HOUR" or "DAY" or "WEEK" or "MONTH") ||
            item.Weekday is not (null or "MONDAY" or "TUESDAY" or "WEDNESDAY" or "THURSDAY" or "FRIDAY" or "SATURDAY" or "SUNDAY") ||
            item.WeekdayQualifier is not (null or "PREVIOUS" or "THIS" or "NEXT" or "UNSPECIFIED")))
            errors["temporalSuggestions"] = ["Temporal suggestions must preserve source evidence and use valid proposal-local targets."];
        if (draft.Commitments.Any(item => string.IsNullOrWhiteSpace(item.Description) || item.Description.Length > 2_000 ||
            !Enum.TryParse<CommitmentCategory>(item.Category, false, out var category) || !Enum.IsDefined(category) ||
            item.AssignedUserId == Guid.Empty)) errors["commitments"] = ["Commitment fields are invalid or exceed their supported lengths."];
        if (requireConfirmation)
        {
            if (activity.CustomerId is null && activity.NewCustomer is null) errors["activity.customerId"] = ["Select an existing Customer or complete a new Customer draft before confirmation."];
            if (activity.NewCustomer is { } newCustomer && (string.IsNullOrWhiteSpace(newCustomer.LegalName) ||
                activity.CustomerDecisionState is not ("AUTO_NEW_CUSTOMER_DRAFT" or "USER_EDITED_NEW_CUSTOMER_DRAFT" or "USER_CONFIRMED_DISTINCT")))
                errors["activity.newCustomer.legalName"] = ["Provide a legal name and explicitly review the new Customer draft."];
            if (activity.ActivityDateLocal is null) errors["activity.activityDateLocal"] = ["Provide an Activity date before confirmation."];
            if (activity.ActivityTimeLocal is null) errors["activity.activityTimeLocal"] = ["Provide and review an Activity time."];
            if (draft.Commitments.Any(item => item.Selected && item.AssignedUserId is null)) errors["commitments"] = ["Select an active assignee for every Commitment you include."];
        }
        return errors.Count == 0;
    }

    private static AiProposalDraft DeserializeDraft(string json, int schemaVersion) =>
        NormalizeStoredDraft(json, schemaVersion).Deserialize<AiProposalDraft>(JsonOptions) ?? throw new JsonException();

    private static JsonObject NormalizeStoredDraft(string json, int schemaVersion = AiProposal.CurrentSchemaVersion)
    {
        var root = JsonNode.Parse(json)?.AsObject() ?? throw new JsonException();
        if (root["activity"] is JsonObject activity)
        {
            activity.Remove("dateConfirmed");
            var customerId = activity["customerId"];
            var activityDate = activity["activityDateLocal"];
            activity["customerDecisionState"] ??= customerId is null ? schemaVersion == 1 ? "LEGACY_UNRESOLVED" : "UNINITIALIZED" : "USER_SELECTED";
            activity["suggestedCustomerId"] ??= null;
            activity["newCustomer"] ??= null;
            activity["acknowledgedDuplicateIds"] ??= new JsonArray();
            activity["activityDateState"] ??= activityDate is null ? schemaVersion == 1 ? "LEGACY_UNRESOLVED" : "UNINITIALIZED" : "USER_EDITED";
            activity["activityDateSource"] ??= activityDate is null ? "UNRESOLVED" : "MANUAL";
            activity["activityDateSourceClipId"] ??= null;
            activity["contactResolutions"] ??= new JsonArray();
        }
        if (root["commitments"] is JsonArray commitments)
        {
            foreach (var item in commitments.OfType<JsonObject>()) item.Remove("dueDateReviewed");
        }
        if (root["temporalSuggestions"] is JsonArray suggestions)
        {
            foreach (var item in suggestions.OfType<JsonObject>())
            {
                if (!item.ContainsKey("interpretation"))
                    item["interpretation"] = item["proposedDateLocal"] is null ? "UNRESOLVED" : "EXACT";
                if (!item.ContainsKey("boundaryDateLocal")) item["boundaryDateLocal"] = null;
            }
        }
        return root;
    }
    private static Guid StableId(Guid jobId, int index)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{jobId:N}:{index}"));
        return new Guid(bytes.AsSpan(0, 16));
    }
    private static string Fingerprint(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    private static bool ValidKey(string value) => value.Length is >= 16 and <= 128;
    private static bool IsValidTimeZone(string value)
        => AiProposalTemporalResolver.TryFindTimeZone(value, out _);
    private static Dictionary<string, string[]> Error(string field, string message) => new(StringComparer.Ordinal) { [field] = [message] };
}
