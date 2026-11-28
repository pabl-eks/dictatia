using Dictatia.Api.Shared.Application;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dictatia.Api.Activities.Application;
using Dictatia.Api.Commitments.Domain;
using Dictatia.Api.Customers.Application;
using Dictatia.Api.Customers.Domain;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Dictatia.Api.Commitments.Application;

public sealed record CommitmentListQuery(
    int Page,
    int PageSize,
    CommitmentStatus? Status,
    CommitmentCategory? Category,
    Guid? AssignedUserId,
    Guid? CustomerId,
    Guid? ActivityId,
    DateOnly? DueDateFrom,
    DateOnly? DueDateTo,
    bool WithoutDueDate,
    IReadOnlyList<string>? SubjectTerms = null,
    bool DescendingDueDate = false);

public sealed record CommitmentListResult(IReadOnlyList<Commitment> Items, int Page, int PageSize, int Total);
public sealed record OpenCommitmentSearchItem(Guid Id, string Description, DateOnly? DueDate, Guid? CustomerId, string Status);

public sealed record CommitmentCreateResult(
    Commitment? Commitment,
    bool Replayed,
    Dictionary<string, string[]> Errors,
    string? ConflictCode)
{
    public static CommitmentCreateResult Validation(Dictionary<string, string[]> errors) => new(null, false, errors, null);
    public static CommitmentCreateResult Conflict(string code) => new(null, false, [], code);
    public static CommitmentCreateResult Success(Commitment commitment, bool replayed) => new(commitment, replayed, [], null);
}

public sealed record CommitmentMutationResult(
    Commitment? Commitment,
    Dictionary<string, string[]> Errors,
    string? ConflictCode)
{
    public static CommitmentMutationResult NotFound => new(null, [], "not_found");
    public static CommitmentMutationResult PreconditionRequired => new(null, [], "precondition_required");
    public static CommitmentMutationResult PreconditionFailed => new(null, [], "precondition_failed");
    public static CommitmentMutationResult Validation(Dictionary<string, string[]> errors) => new(null, errors, null);
    public static CommitmentMutationResult Conflict(string code) => new(null, [], code);
    public static CommitmentMutationResult Success(Commitment commitment) => new(commitment, [], null);
}

/// <summary>
/// Owns Commitment use cases while resolving Activity references through the
/// Activities application boundary and customer references through Customers.
/// </summary>
public sealed class CommitmentService(
    DictatiaDbContext db,
    IdempotencyStore idempotency,
    CustomerService customers,
    ActiveMembershipService memberships,
    IActivityCustomerReferenceChecker activityReferences)
{

    internal Task<bool> HasWorkspaceDataAsync(CancellationToken cancellationToken) =>
        db.Commitments.AnyAsync(cancellationToken);

    private const string CreateOperation = "commitment.create";

    public async Task<CommitmentCreateResult> CreateAsync(
        CreateCommitmentCommand request,
        CustomerActor actor,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var errors = ValidateValues(request.Description, request.Category, request.AssignedUserId,
            request.DueDate, request.ActivityId, request.CustomerId);
        if (errors.Count > 0) return CommitmentCreateResult.Validation(errors);

        var activityCustomerId = request.ActivityId is { } activityId
            ? await activityReferences.GetCustomerIdAsync(activityId, cancellationToken)
            : null;
        if (request.ActivityId is not null && activityCustomerId is null)
            return CommitmentCreateResult.Conflict("commitment_reference_not_found");
        if (request.CustomerId is { } requestedCustomerId &&
            !await customers.CustomerExistsAsync(requestedCustomerId, cancellationToken))
            return CommitmentCreateResult.Conflict("commitment_reference_not_found");
        if (activityCustomerId is { } activityOwner && request.CustomerId is { } explicitCustomerId && activityOwner != explicitCustomerId)
            return CommitmentCreateResult.Conflict("commitment_customer_mismatch");

        // The Activity is the authoritative source for the optional Customer
        // association when no explicit customerId was supplied. The response
        // exposes the derived value, so this is not a hidden authorization path.
        var customerId = request.CustomerId ?? activityCustomerId;
        var fingerprint = CanonicalJson.Fingerprint(JsonSerializer.SerializeToDocument(new
        {
            description = request.Description?.Trim(),
            category = request.Category.ToString(),
            assignedUserId = request.AssignedUserId,
            dueDate = request.DueDate,
            activityId = request.ActivityId,
            customerId
        }));

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (customerId is { } lockedCustomer && !await customers.LockCustomerReferenceAsync(lockedCustomer, cancellationToken))
            return CommitmentCreateResult.Conflict("commitment_reference_not_found");

        var now = DateTime.UtcNow;
        var existing = await idempotency.FindAsync(actor.Kind, actor.Id, CreateOperation, null, idempotencyKey, cancellationToken);
        if (existing is not null && existing.ExpiresAtUtc > now)
        {
            if (!string.Equals(existing.RequestFingerprint, fingerprint, StringComparison.Ordinal))
                return CommitmentCreateResult.Conflict("idempotency_conflict");
            var replay = existing.CustomerId is { } commitmentId
                ? await db.Commitments.SingleOrDefaultAsync(item => item.Id == commitmentId, cancellationToken)
                : null;
            if (replay is null) return CommitmentCreateResult.Conflict("idempotency_conflict");
            await transaction.CommitAsync(cancellationToken);
            return CommitmentCreateResult.Success(replay, true);
        }

        if (existing is not null) idempotency.Remove(existing);
        if (!await memberships.IsActiveAsync(request.AssignedUserId, cancellationToken))
            return CommitmentCreateResult.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["assignedUserId"] = ["The assigned user must be an active member."]
            });

        Commitment commitment;
        try
        {
            commitment = new Commitment(request.Description!, request.Category, request.AssignedUserId, request.DueDate,
                request.ActivityId, customerId, now, actor.UserId, actor.IntegrationId);
        }
        catch (ArgumentException exception)
        {
            return CommitmentCreateResult.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["description"] = [exception.Message]
            });
        }

        db.Commitments.Add(commitment);
        idempotency.Record(actor.Kind, actor.Id, CreateOperation,
            idempotencyKey, fingerprint, commitment.Id, null, null, now);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return CommitmentCreateResult.Success(commitment, false);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            await transaction.RollbackAsync(cancellationToken);
            var replayOperation = await idempotency.FindAsync(actor.Kind, actor.Id, CreateOperation, null, idempotencyKey, cancellationToken);
            if (replayOperation is not null && string.Equals(replayOperation.RequestFingerprint, fingerprint, StringComparison.Ordinal) && replayOperation.CustomerId is { } replayId)
            {
                var replay = await db.Commitments.SingleOrDefaultAsync(item => item.Id == replayId, cancellationToken);
                if (replay is not null) return CommitmentCreateResult.Success(replay, true);
            }
            return CommitmentCreateResult.Conflict("idempotency_conflict");
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            await transaction.RollbackAsync(cancellationToken);
            return CommitmentCreateResult.Conflict("commitment_reference_not_found");
        }
    }

    /// <summary>
    /// Stages a Commitment for the AI proposal confirmation coordinator inside
    /// its existing PostgreSQL transaction. The proposal owns idempotency for
    /// the composite operation; this method reuses Commitment validation and
    /// domain rules without starting/committing a nested transaction or
    /// persisting a separate create-operation record.
    /// </summary>
    internal async Task<CoordinatedCreateResult> CreateForAiProposalAsync(
        CreateCommitmentCommand request,
        Guid customerId,
        Guid activityId,
        Guid confirmingUserId,
        CancellationToken cancellationToken)
    {
        var result = await CreateInTransactionAsync(request, customerId, activityId, confirmingUserId,
            DateTime.UtcNow, CommitmentCreationOrigin.HUMAN_CONFIRMED_AI_PROPOSAL,
            saveChanges: true, cancellationToken);
        return new(result.Commitment?.Id, result.Errors, result.ConflictCode);
    }

    internal async Task<CoordinatedCreateResult> CreateForDemoDataInTransactionAsync(
        CreateCommitmentCommand request, Guid customerId, Guid activityId, Guid administratorUserId,
        DateTime nowUtc, CancellationToken cancellationToken)
    {
        var result = await CreateInTransactionAsync(request, customerId, activityId, administratorUserId,
            nowUtc, CommitmentCreationOrigin.STANDARD, saveChanges: false, cancellationToken);
        return new(result.Commitment?.Id, result.Errors, result.ConflictCode);
    }

    private async Task<CommitmentCreateResult> CreateInTransactionAsync(
        CreateCommitmentCommand request, Guid customerId, Guid activityId, Guid actorUserId,
        DateTime nowUtc, CommitmentCreationOrigin creationOrigin, bool saveChanges,
        CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Commitment creation requires the caller's transaction.");
        if (actorUserId == Guid.Empty || customerId == Guid.Empty || activityId == Guid.Empty)
            return CommitmentCreateResult.Conflict("commitment_reference_not_found");

        var errors = ValidateValues(request.Description, request.Category, request.AssignedUserId,
            request.DueDate, activityId, customerId);
        if (errors.Count > 0) return CommitmentCreateResult.Validation(errors);

        var activityCustomerId = await activityReferences.GetCustomerIdAsync(activityId, cancellationToken);
        if (activityCustomerId is null || activityCustomerId.Value != customerId ||
            !await customers.CustomerExistsAsync(customerId, cancellationToken))
            return CommitmentCreateResult.Conflict("commitment_customer_mismatch");

        if (!await customers.LockCustomerReferenceAsync(customerId, cancellationToken))
            return CommitmentCreateResult.Conflict("commitment_reference_not_found");
        if (!await memberships.LockActiveAsync(request.AssignedUserId, cancellationToken))
            return CommitmentCreateResult.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["assignedUserId"] = ["The assigned user must be an active member."]
            });

        Commitment commitment;
        try
        {
            commitment = new Commitment(request.Description!, request.Category, request.AssignedUserId,
                request.DueDate, activityId, customerId, nowUtc, actorUserId,
                integrationId: null,
                creationOrigin: creationOrigin);
        }
        catch (ArgumentException exception)
        {
            return CommitmentCreateResult.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["description"] = [exception.Message]
            });
        }

        db.Commitments.Add(commitment);
        if (saveChanges) await db.SaveChangesAsync(cancellationToken);
        return CommitmentCreateResult.Success(commitment, replayed: false);
    }

    public async Task<CommitmentListResult> ListAsync(CommitmentListQuery request, CancellationToken cancellationToken)
    {
        var query = FilterList(request);
        var total = await query.CountAsync(cancellationToken);
        var items = await PageList(query, request).ToListAsync(cancellationToken);
        return new CommitmentListResult(items, request.Page, request.PageSize, total);
    }

    public async Task<(IReadOnlyList<OpenCommitmentSearchItem> Items, int Total)> SearchOpenAsync(
        int limit, Guid? assignedUserId, Guid? customerId, DateOnly? dueDateFrom, DateOnly? dueDateTo,
        IReadOnlyList<string> subjectTerms, bool descendingDueDate, CancellationToken cancellationToken)
    {
        var request = new CommitmentListQuery(1, limit, CommitmentStatus.OPEN, null, assignedUserId,
            customerId, null, dueDateFrom, dueDateTo, false, subjectTerms, descendingDueDate);
        var query = FilterList(request);
        var total = await query.CountAsync(cancellationToken);
        var items = await PageList(query, request)
            .Select(item => new OpenCommitmentSearchItem(item.Id, item.Description, item.DueDate, item.CustomerId,
                nameof(CommitmentStatus.OPEN)))
            .ToListAsync(cancellationToken);
        return (items, total);
    }

    private IQueryable<Commitment> FilterList(CommitmentListQuery request)
    {
        var query = db.Commitments.AsNoTracking().AsQueryable();
        if (request.Status is { } status) query = query.Where(item => item.Status == status);
        if (request.Category is { } category) query = query.Where(item => item.Category == category);
        if (request.AssignedUserId is { } assignedUserId) query = query.Where(item => item.AssignedUserId == assignedUserId);
        if (request.CustomerId is { } customerId) query = query.Where(item => item.CustomerId == customerId);
        if (request.ActivityId is { } activityId) query = query.Where(item => item.ActivityId == activityId);
        if (request.WithoutDueDate) query = query.Where(item => item.DueDate == null);
        if (request.DueDateFrom is { } from) query = query.Where(item => item.DueDate >= from);
        if (request.DueDateTo is { } to) query = query.Where(item => item.DueDate <= to);
        foreach (var term in request.SubjectTerms ?? [])
        {
            var escaped = term.Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);
            var pattern = $"%{escaped}%";
            query = query.Where(item => EF.Functions.ILike(item.Description, pattern, "\\"));
        }

        return query;
    }

    private static IQueryable<Commitment> PageList(IQueryable<Commitment> query, CommitmentListQuery request)
    {
        var datedFirst = query.OrderBy(item => item.DueDate == null);
        var ordered = request.DescendingDueDate
            ? datedFirst.ThenByDescending(item => item.DueDate)
            : datedFirst.ThenBy(item => item.DueDate);
        return ordered
            .ThenByDescending(item => item.UpdatedAtUtc)
            .ThenBy(item => item.Id)
            .Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize);
    }

    public Task<Commitment?> GetAsync(Guid commitmentId, CancellationToken cancellationToken) =>
        db.Commitments.AsNoTracking().SingleOrDefaultAsync(item => item.Id == commitmentId, cancellationToken);

    public async Task<CommitmentMutationResult> DeleteAsync(Guid commitmentId, string? ifMatch,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) return CommitmentMutationResult.PreconditionRequired;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var commitment = await db.Commitments.FromSqlInterpolated(
            $"SELECT * FROM \"dictatia\".\"Commitments\" WHERE \"Id\" = {commitmentId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
        if (commitment is null) return CommitmentMutationResult.NotFound;
        if (!CustomerService.ETagMatches(commitment.ConcurrencyToken, ifMatch))
            return CommitmentMutationResult.PreconditionFailed;

        db.Commitments.Remove(commitment);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return CommitmentMutationResult.Success(commitment);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            return CommitmentMutationResult.PreconditionFailed;
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            await transaction.RollbackAsync(cancellationToken);
            return CommitmentMutationResult.Conflict("commitment_reference_conflict");
        }
    }

    public async Task<CommitmentMutationResult> UpdateAsync(Guid commitmentId, JsonObject patch,
        CustomerActor actor, string? ifMatch, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) return CommitmentMutationResult.PreconditionRequired;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var commitment = await db.Commitments.FromSqlInterpolated($"SELECT * FROM \"dictatia\".\"Commitments\" WHERE \"Id\" = {commitmentId} FOR UPDATE").SingleOrDefaultAsync(cancellationToken);
        if (commitment is null) return CommitmentMutationResult.NotFound;
        if (!CustomerService.ETagMatches(commitment.ConcurrencyToken, ifMatch)) return CommitmentMutationResult.PreconditionFailed;
        if (commitment.Status != CommitmentStatus.OPEN) return CommitmentMutationResult.Conflict("commitment_terminal");

        var values = new PatchValues(commitment);
        var errors = ApplyPatch(values, patch);
        if (errors.Count > 0) return CommitmentMutationResult.Validation(errors);
        errors = ValidateValues(values.Description, values.Category, values.AssignedUserId, values.DueDate,
            commitment.ActivityId, commitment.CustomerId);
        if (errors.Count > 0) return CommitmentMutationResult.Validation(errors);
        if (values.AssignedUserId != commitment.AssignedUserId && !await memberships.IsActiveAsync(values.AssignedUserId, cancellationToken))
            return CommitmentMutationResult.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["assignedUserId"] = ["The assigned user must be an active member."]
            });

        if (values.EqualsCurrent(commitment))
        {
            await transaction.CommitAsync(cancellationToken);
            return CommitmentMutationResult.Success(commitment);
        }

        try
        {
            commitment.ApplyUpdate(values.Description!, values.Category, values.AssignedUserId, values.DueDate, values.Status,
                DateTime.UtcNow, actor.UserId, actor.IntegrationId);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return CommitmentMutationResult.Success(commitment);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            return CommitmentMutationResult.PreconditionFailed;
        }
    }

    private static Dictionary<string, string[]> ValidateValues(string? description, CommitmentCategory category, Guid assignedUserId,
        DateOnly? dueDate, Guid? activityId, Guid? customerId)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var normalized = description?.Trim() ?? string.Empty;
        if (normalized.Length is < 1 or > 2_000) errors["description"] = ["Description is required and must not exceed 2000 characters."];
        if (!Enum.IsDefined(category)) errors["category"] = ["Category must be TASK, FOLLOW_UP, DELIVERABLE or OTHER."];
        if (assignedUserId == Guid.Empty) errors["assignedUserId"] = ["AssignedUserId must be a valid UUID."];
        if (activityId == Guid.Empty) errors["activityId"] = ["ActivityId must be a valid UUID or null."];
        if (customerId == Guid.Empty) errors["customerId"] = ["CustomerId must be a valid UUID or null."];
        _ = dueDate;
        return errors;
    }

    private static Dictionary<string, string[]> ApplyPatch(PatchValues values, JsonObject patch)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var item in patch)
        {
            try
            {
                switch (item.Key)
                {
                    case "description": values.Description = ReadRequiredString(item.Value, item.Key); break;
                    case "category": values.Category = ReadEnum<CommitmentCategory>(item.Value, item.Key); break;
                    case "assignedUserId": values.AssignedUserId = ReadRequired<Guid>(item.Value, item.Key); break;
                    case "dueDate": values.DueDate = ReadNullable<DateOnly>(item.Value); break;
                    case "status": values.Status = ReadEnum<CommitmentStatus>(item.Value, item.Key); break;
                    case "activityId":
                    case "customerId": errors[item.Key] = ["Relationship fields are immutable."]; break;
                    default: errors[item.Key] = ["The field is not writable."]; break;
                }
            }
            catch (JsonException) { errors[item.Key] = ["The field has an invalid value."]; }
        }
        return errors;
    }

    private static string ReadRequiredString(JsonNode? node, string name) =>
        node is null || node.GetValueKind() == System.Text.Json.JsonValueKind.Null
            ? throw new JsonException(name)
            : JsonSerializer.Deserialize<string>(node.ToJsonString()) ?? throw new JsonException(name);

    private static T ReadRequired<T>(JsonNode? node, string name) =>
        node is null || node.GetValueKind() == System.Text.Json.JsonValueKind.Null
            ? throw new JsonException(name)
            : JsonSerializer.Deserialize<T>(node.ToJsonString()) ?? throw new JsonException(name);

    private static T? ReadNullable<T>(JsonNode? node) =>
        node is null || node.GetValueKind() == System.Text.Json.JsonValueKind.Null ? default : JsonSerializer.Deserialize<T>(node.ToJsonString());

    private static T ReadEnum<T>(JsonNode? node, string name) where T : struct, Enum
    {
        var value = ReadRequiredString(node, name);
        return Enum.TryParse<T>(value, false, out var parsed) && Enum.IsDefined(parsed) ? parsed : throw new JsonException(name);
    }

    public sealed record CreateCommitmentCommand(string? Description, CommitmentCategory Category, Guid AssignedUserId,
        DateOnly? DueDate, Guid? ActivityId, Guid? CustomerId);

    private sealed class PatchValues(Commitment commitment)
    {
        public string Description { get; set; } = commitment.Description;
        public CommitmentCategory Category { get; set; } = commitment.Category;
        public Guid AssignedUserId { get; set; } = commitment.AssignedUserId;
        public DateOnly? DueDate { get; set; } = commitment.DueDate;
        public CommitmentStatus Status { get; set; } = commitment.Status;

        public bool EqualsCurrent(Commitment value) =>
            Description.Trim() == value.Description && Category == value.Category && AssignedUserId == value.AssignedUserId &&
            DueDate == value.DueDate && Status == value.Status;
    }
}

public sealed class CommitmentReferenceChecker(DictatiaDbContext db) : ICustomerCommitmentReferenceChecker, IActivityCommitmentReferenceChecker
{
    Task<bool> ICustomerCommitmentReferenceChecker.HasCommitmentsAsync(Guid customerId, CancellationToken cancellationToken) =>
        db.Commitments.AsNoTracking().AnyAsync(item => item.CustomerId == customerId, cancellationToken);

    Task<bool> IActivityCommitmentReferenceChecker.HasCommitmentsAsync(Guid activityId, CancellationToken cancellationToken) =>
        db.Commitments.AsNoTracking().AnyAsync(item => item.ActivityId == activityId, cancellationToken);
}
