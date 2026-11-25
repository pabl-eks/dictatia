using System.Text.Json;
using System.Text.Json.Nodes;
using Dictatia.Api.Customers.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Dictatia.Api.Customers.Application;

public sealed record CommercialGroupListQuery(string? Query, int Page, int PageSize);

public sealed record CommercialGroupListResult(
    IReadOnlyList<CommercialGroup> Items,
    int Page,
    int PageSize,
    int Total);

public sealed record CommercialGroupCreateResult(
    CommercialGroup? Group,
    bool Replayed,
    Dictionary<string, string[]> Errors,
    string? ConflictCode)
{
    public static CommercialGroupCreateResult Validation(Dictionary<string, string[]> errors) => new(null, false, errors, null);
    public static CommercialGroupCreateResult Conflict(string code) => new(null, false, [], code);
    public static CommercialGroupCreateResult Created(CommercialGroup group, bool replayed) => new(group, replayed, [], null);
}

public sealed record CommercialGroupMutationResult(
    CommercialGroup? Group,
    Dictionary<string, string[]> Errors,
    string? ConflictCode)
{
    public static CommercialGroupMutationResult NotFound => new(null, [], "not_found");
    public static CommercialGroupMutationResult PreconditionRequired => new(null, [], "precondition_required");
    public static CommercialGroupMutationResult PreconditionFailed => new(null, [], "precondition_failed");
    public static CommercialGroupMutationResult Conflict(string code) => new(null, [], code);
    public static CommercialGroupMutationResult Validation(Dictionary<string, string[]> errors) => new(null, errors, null);
    public static CommercialGroupMutationResult Success(CommercialGroup group) => new(group, [], null);
}

public sealed class CommercialGroupService(DictatiaDbContext db)
{
    private const string CreateOperation = "commercial-group.create";

    public async Task<CommercialGroupCreateResult> CreateAsync(
        string? name,
        string? description,
        CustomerActor actor,
        string idempotencyKey,
        string fingerprint,
        CancellationToken cancellationToken)
    {
        var errors = Validate(name, description, out var normalizedName, out var normalizedDescription);
        if (errors.Count > 0) return CommercialGroupCreateResult.Validation(errors);
        var comparisonName = CommercialGroupNameNormalization.NormalizeComparison(normalizedName);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockCreateAsync(actor, idempotencyKey, cancellationToken);
        var now = DateTime.UtcNow;
        var existing = await db.CommercialGroupCreationOperations.SingleOrDefaultAsync(
            operation => operation.ActorKind == actor.Kind &&
                         operation.ActorId == actor.Id &&
                         operation.Operation == CreateOperation &&
                         operation.IdempotencyKey == idempotencyKey,
            cancellationToken);

        if (existing is not null && existing.ExpiresAtUtc > now)
        {
            if (!string.Equals(existing.RequestFingerprint, fingerprint, StringComparison.Ordinal))
                return CommercialGroupCreateResult.Conflict("commercial_group_idempotency_conflict");

            var replay = existing.GroupId is { } groupId
                ? await db.CommercialGroups.SingleOrDefaultAsync(group => group.Id == groupId, cancellationToken)
                : null;
            if (replay is null) return CommercialGroupCreateResult.Conflict("commercial_group_idempotency_conflict");
            await transaction.CommitAsync(cancellationToken);
            return CommercialGroupCreateResult.Created(replay, true);
        }

        if (existing is not null) db.CommercialGroupCreationOperations.Remove(existing);
        if (await db.CommercialGroups.AnyAsync(group => group.NormalizedName == comparisonName, cancellationToken))
            return CommercialGroupCreateResult.Conflict("commercial_group_name_conflict");

        var group = new CommercialGroup(normalizedName, normalizedDescription, now, actor.UserId, actor.IntegrationId);
        db.CommercialGroups.Add(group);
        db.CommercialGroupCreationOperations.Add(new CommercialGroupCreationOperation(
            actor.Kind, actor.Id, CreateOperation, idempotencyKey, fingerprint, group.Id, now));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return CommercialGroupCreateResult.Created(group, false);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            await transaction.RollbackAsync(cancellationToken);
            if (await db.CommercialGroups.AsNoTracking().AnyAsync(group => group.NormalizedName == comparisonName, cancellationToken))
                return CommercialGroupCreateResult.Conflict("commercial_group_name_conflict");
            return CommercialGroupCreateResult.Conflict("commercial_group_idempotency_conflict");
        }
    }

    internal Task<CommercialGroupCreateResult> CreateForDemoDataInTransactionAsync(
        string? name, string? description, Guid administratorUserId, DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Demo CommercialGroup creation requires the seed transaction.");
        if (administratorUserId == Guid.Empty)
            return Task.FromResult(CommercialGroupCreateResult.Conflict("commercial_group_reference_not_found"));

        var errors = Validate(name, description, out var normalizedName, out var normalizedDescription);
        if (errors.Count > 0) return Task.FromResult(CommercialGroupCreateResult.Validation(errors));
        var normalizedComparison = CommercialGroupNameNormalization.NormalizeComparison(normalizedName);
        if (db.CommercialGroups.Local.Any(group => group.NormalizedName == normalizedComparison))
            return Task.FromResult(CommercialGroupCreateResult.Conflict("commercial_group_name_conflict"));

        var group = new CommercialGroup(normalizedName, normalizedDescription, nowUtc, administratorUserId, null);
        db.CommercialGroups.Add(group);
        return Task.FromResult(CommercialGroupCreateResult.Created(group, replayed: false));
    }

    public async Task<CommercialGroupListResult> ListAsync(CommercialGroupListQuery request, CancellationToken cancellationToken)
    {
        var query = db.CommercialGroups.AsNoTracking().AsQueryable();
        var normalizedQuery = CommercialGroupNameNormalization.NormalizeComparison(
            CommercialGroupNameNormalization.NormalizeDisplay(request.Query ?? string.Empty));
        if (!string.IsNullOrWhiteSpace(normalizedQuery))
            query = query.Where(group => EF.Functions.ILike(group.NormalizedName, $"%{EscapeLike(normalizedQuery)}%"));

        var total = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderBy(group => group.NormalizedName)
            .ThenBy(group => group.Id)
            .Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize)
            .ToListAsync(cancellationToken);
        return new CommercialGroupListResult(items, request.Page, request.PageSize, total);
    }

    public Task<CommercialGroup?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        db.CommercialGroups.AsNoTracking().SingleOrDefaultAsync(group => group.Id == id, cancellationToken);

    public async Task<CommercialGroupMutationResult> UpdateAsync(
        Guid id,
        JsonObject patch,
        CustomerActor actor,
        string? ifMatch,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) return CommercialGroupMutationResult.PreconditionRequired;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var group = await LockGroupAsync(id, cancellationToken);
        if (group is null) return CommercialGroupMutationResult.NotFound;
        if (!CustomerService.ETagMatches(group.ConcurrencyToken, ifMatch)) return CommercialGroupMutationResult.PreconditionFailed;

        var values = new GroupPatchValues(group);
        var patchErrors = ApplyPatch(values, patch);
        if (patchErrors.Count > 0) return CommercialGroupMutationResult.Validation(patchErrors);
        var errors = Validate(values.Name, values.Description, out var normalizedName, out var normalizedDescription);
        if (errors.Count > 0) return CommercialGroupMutationResult.Validation(errors);

        if (string.Equals(group.Name, normalizedName, StringComparison.Ordinal) &&
            string.Equals(group.Description, normalizedDescription, StringComparison.Ordinal))
        {
            await transaction.CommitAsync(cancellationToken);
            return CommercialGroupMutationResult.Success(group);
        }

        group.ApplyUpdate(normalizedName, normalizedDescription, DateTime.UtcNow, actor.UserId, actor.IntegrationId);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return CommercialGroupMutationResult.Success(group);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            return CommercialGroupMutationResult.PreconditionFailed;
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            await transaction.RollbackAsync(cancellationToken);
            return CommercialGroupMutationResult.Conflict("commercial_group_name_conflict");
        }
    }

    public async Task<CommercialGroupMutationResult> DeleteAsync(
        Guid id,
        string? ifMatch,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) return CommercialGroupMutationResult.PreconditionRequired;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var group = await LockGroupAsync(id, cancellationToken);
        if (group is null) return CommercialGroupMutationResult.NotFound;
        if (!CustomerService.ETagMatches(group.ConcurrencyToken, ifMatch)) return CommercialGroupMutationResult.PreconditionFailed;

        db.CommercialGroups.Remove(group);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return CommercialGroupMutationResult.Success(group);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            return CommercialGroupMutationResult.PreconditionFailed;
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            await transaction.RollbackAsync(cancellationToken);
            return CommercialGroupMutationResult.Conflict("commercial_group_in_use");
        }
    }

    private async Task<CommercialGroup?> LockGroupAsync(Guid id, CancellationToken cancellationToken) =>
        await db.CommercialGroups
            .FromSqlInterpolated($"SELECT * FROM \"dictatia\".\"CommercialGroups\" WHERE \"Id\" = {id} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);

    private async Task LockCreateAsync(CustomerActor actor, string key, CancellationToken cancellationToken)
    {
        var lockKey = $"{CreateOperation}:{actor.Kind}:{actor.Id:D}:{key}";
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))",
            cancellationToken);
    }

    private static Dictionary<string, string[]> Validate(
        string? name,
        string? description,
        out string normalizedName,
        out string? normalizedDescription)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        normalizedName = CommercialGroupNameNormalization.NormalizeDisplay(name ?? string.Empty);
        normalizedDescription = NormalizeDescription(description);
        var normalizedComparison = CommercialGroupNameNormalization.NormalizeComparison(normalizedName);
        if (normalizedName.Length is < 1 or > 100 || normalizedComparison.Length > 100)
            errors["name"] = ["Name is required and must be 1 to 100 characters after normalization."];
        if (normalizedDescription is not null && normalizedDescription.Length > 500)
            errors["description"] = ["Description must not exceed 500 characters."];
        return errors;
    }

    private static Dictionary<string, string[]> ApplyPatch(GroupPatchValues values, JsonObject patch)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var item in patch)
        {
            switch (item.Key)
            {
                case "name":
                    if (ReadRequiredString(item.Value, out var name, errors, item.Key)) values.Name = name;
                    break;
                case "description":
                    if (ReadNullableString(item.Value, out var description, errors, item.Key)) values.Description = description;
                    break;
                default:
                    errors[item.Key] = ["The field is not writable."];
                    break;
            }
        }
        return errors;
    }

    private static bool ReadRequiredString(JsonNode? node, out string value, Dictionary<string, string[]> errors, string name)
    {
        if (node is JsonValue json && json.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text))
        {
            value = text;
            return true;
        }

        value = string.Empty;
        errors[name] = ["The field is required and must be a non-empty string."];
        return false;
    }

    private static bool ReadNullableString(JsonNode? node, out string? value, Dictionary<string, string[]> errors, string name)
    {
        if (node is null || node.GetValueKind() == JsonValueKind.Null)
        {
            value = null;
            return true;
        }
        if (node is JsonValue json && json.TryGetValue<string>(out var text))
        {
            value = text;
            return true;
        }

        value = null;
        errors[name] = ["The field must be a string or null."];
        return false;
    }

    private static string? NormalizeDescription(string? value)
    {
        if (value is null) return null;
        var normalized = value.Trim();
        return normalized.Length == 0 ? null : normalized;
    }

    private static string EscapeLike(string value) => value
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("%", "\\%", StringComparison.Ordinal)
        .Replace("_", "\\_", StringComparison.Ordinal);

    private sealed class GroupPatchValues(CommercialGroup group)
    {
        public string Name { get; set; } = group.Name;
        public string? Description { get; set; } = group.Description;
    }
}
