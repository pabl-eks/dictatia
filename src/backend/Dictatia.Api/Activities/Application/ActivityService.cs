using System.Text.Json;
using System.Text.Json.Nodes;
using Dictatia.Api.Activities.Domain;
using Dictatia.Api.Customers.Application;
using Dictatia.Api.Customers.Domain;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Dictatia.Api.Shared.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Dictatia.Api.Activities.Application;

public interface IActivityContactReferenceChecker
{
    Task<IReadOnlySet<Guid>> GetOwnedContactIdsAsync(Guid customerId, IReadOnlyCollection<Guid> contactIds, CancellationToken cancellationToken);
}

public interface ICustomerActivityReferenceChecker
{
    Task<bool> HasActivitiesAsync(Guid customerId, CancellationToken cancellationToken);
}

public interface IContactActivityReferenceChecker
{
    Task<bool> HasActivitiesAsync(Guid contactId, CancellationToken cancellationToken);
}

public interface IActivityCommitmentReferenceChecker
{
    Task<bool> HasCommitmentsAsync(Guid activityId, CancellationToken cancellationToken);
}

public interface IActivityCustomerReferenceChecker
{
    Task<Guid?> GetCustomerIdAsync(Guid activityId, CancellationToken cancellationToken);
}

public sealed record ActivityCreateResult(Activity? Activity, bool Replayed, Dictionary<string, string[]> Errors, string? ConflictCode)
{
    public static ActivityCreateResult Validation(Dictionary<string, string[]> errors) => new(null, false, errors, null);
    public static ActivityCreateResult Conflict(string code) => new(null, false, [], code);
    public static ActivityCreateResult Success(Activity activity, bool replayed) => new(activity, replayed, [], null);
}

public sealed record ActivityMutationResult(Activity? Activity, Dictionary<string, string[]> Errors, string? ConflictCode)
{
    public static ActivityMutationResult NotFound => new(null, [], "not_found");
    public static ActivityMutationResult PreconditionRequired => new(null, [], "precondition_required");
    public static ActivityMutationResult PreconditionFailed => new(null, [], "precondition_failed");
    public static ActivityMutationResult Validation(Dictionary<string, string[]> errors) => new(null, errors, null);
    public static ActivityMutationResult Conflict(string code) => new(null, [], code);
    public static ActivityMutationResult Success(Activity activity) => new(activity, [], null);
}

public sealed class ActivityService(
    DictatiaDbContext db,
    CustomerService customers,
    IActivityContactReferenceChecker contactReferences,
    IActivityCommitmentReferenceChecker commitmentReferences)
{
    private const string CreateOperation = "activity.create";

    public async Task<ActivityCreateResult> CreateAsync(
        Guid customerId,
        CreateActivityCommand request,
        CustomerActor actor,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var errors = ValidateValues(request.Title, request.Type, request.Status, request.StartsAtUtc, request.EndsAtUtc,
            request.Notes, request.Summary, request.Location, request.ResponsibleUserId, request.ContactIds, out var contacts);
        var coordinateErrors = ValidateCoordinates(request.Latitude, request.Longitude, out var coordinates);
        foreach (var error in coordinateErrors) errors[error.Key] = error.Value;
        if (errors.Count > 0) return ActivityCreateResult.Validation(errors);

        var fingerprint = CanonicalJson.Fingerprint(JsonSerializer.SerializeToDocument(new
        {
            title = request.Title,
            type = request.Type.ToString(),
            status = request.Status.ToString(),
            startsAtUtc = request.StartsAtUtc,
            endsAtUtc = request.EndsAtUtc,
            notes = request.Notes,
            summary = request.Summary,
            location = request.Location,
            latitude = coordinates?.Latitude,
            longitude = coordinates?.Longitude,
            responsibleUserId = request.ResponsibleUserId,
            contactIds = contacts
        }));

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await customers.LockCustomerForContactAsync(customerId, cancellationToken) is null)
            return ActivityCreateResult.Conflict("not_found");

        var now = DateTime.UtcNow;
        var existing = await db.CustomerCreationOperations.SingleOrDefaultAsync(operation =>
            operation.ActorKind == actor.Kind && operation.ActorId == actor.Id &&
            operation.Operation == CreateOperation && operation.TargetCustomerId == customerId &&
            operation.IdempotencyKey == idempotencyKey, cancellationToken);
        if (existing is not null && existing.ExpiresAtUtc > now)
        {
            if (!string.Equals(existing.RequestFingerprint, fingerprint, StringComparison.Ordinal))
                return ActivityCreateResult.Conflict("idempotency_conflict");
            var replay = existing.CustomerId is { } activityId
                ? await LoadAsync(activityId, customerId, cancellationToken)
                : null;
            if (replay is null) return ActivityCreateResult.Conflict("idempotency_conflict");
            await transaction.CommitAsync(cancellationToken);
            return ActivityCreateResult.Success(replay, true);
        }

        if (existing is not null) db.CustomerCreationOperations.Remove(existing);
        var referenceErrors = await ValidateReferencesAsync(customerId, contacts, request.ResponsibleUserId, null, cancellationToken);
        if (referenceErrors.Count > 0) return ActivityCreateResult.Validation(referenceErrors);

        var activity = new Activity(customerId, request.Title!, request.Type, request.Status, request.StartsAtUtc,
            request.EndsAtUtc, request.Notes, request.Summary, request.Location, request.ResponsibleUserId,
            now, actor.UserId, actor.IntegrationId, coordinates: coordinates);
        db.Activities.Add(activity);
        foreach (var contactId in contacts)
            db.ActivityContacts.Add(ActivityContact.ForCustomer(activity.Id, contactId, customerId, customerId));
        db.CustomerCreationOperations.Add(new CustomerCreationOperation(actor.Kind, actor.Id, CreateOperation,
            idempotencyKey, fingerprint, activity.Id, customerId, null, now));

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return ActivityCreateResult.Success(activity, false);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            await transaction.RollbackAsync(cancellationToken);
            return ActivityCreateResult.Conflict("activity_reference_conflict");
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            await transaction.RollbackAsync(cancellationToken);
            var replayOperation = await db.CustomerCreationOperations.SingleOrDefaultAsync(operation =>
                operation.ActorKind == actor.Kind && operation.ActorId == actor.Id && operation.Operation == CreateOperation &&
                operation.TargetCustomerId == customerId && operation.IdempotencyKey == idempotencyKey, cancellationToken);
            if (replayOperation is not null && string.Equals(replayOperation.RequestFingerprint, fingerprint, StringComparison.Ordinal) && replayOperation.CustomerId is { } replayId)
            {
                var replay = await LoadAsync(replayId, customerId, cancellationToken);
                if (replay is not null) return ActivityCreateResult.Success(replay, true);
            }
            return ActivityCreateResult.Conflict("idempotency_conflict");
        }
    }

    /// <summary>
    /// Stages an Activity for the AI proposal confirmation coordinator inside
    /// its existing PostgreSQL transaction. Composite confirmation owns
    /// idempotency at the proposal boundary, so this method reuses Activity
    /// validation and persistence without opening or committing a nested
    /// transaction or adding an independent create operation.
    /// </summary>
    internal async Task<ActivityCreateResult> CreateForAiProposalAsync(
        Guid customerId,
        CreateActivityCommand request,
        Guid confirmingUserId,
        CancellationToken cancellationToken)
    {
        return await CreateInTransactionAsync(customerId, request, confirmingUserId, DateTime.UtcNow,
            ActivityCreationOrigin.HUMAN_CONFIRMED_AI_PROPOSAL, saveChanges: true, cancellationToken);
    }

    internal Task<ActivityCreateResult> CreateForDemoDataInTransactionAsync(
        Guid customerId, CreateActivityCommand request, Guid administratorUserId, DateTime nowUtc,
        CancellationToken cancellationToken) =>
        CreateInTransactionAsync(customerId, request, administratorUserId, nowUtc,
            ActivityCreationOrigin.STANDARD, saveChanges: false, cancellationToken);

    private async Task<ActivityCreateResult> CreateInTransactionAsync(
        Guid customerId, CreateActivityCommand request, Guid actorUserId, DateTime nowUtc,
        ActivityCreationOrigin creationOrigin, bool saveChanges, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Activity creation requires the caller's transaction.");
        if (actorUserId == Guid.Empty)
            return ActivityCreateResult.Conflict("activity_reference_conflict");

        var errors = ValidateValues(request.Title, request.Type, request.Status, request.StartsAtUtc, request.EndsAtUtc,
            request.Notes, request.Summary, request.Location, request.ResponsibleUserId, request.ContactIds, out var contacts);
        var coordinateErrors = ValidateCoordinates(request.Latitude, request.Longitude, out var coordinates);
        foreach (var error in coordinateErrors) errors[error.Key] = error.Value;
        if (errors.Count > 0) return ActivityCreateResult.Validation(errors);

        if (await customers.LockCustomerForContactAsync(customerId, cancellationToken) is null)
            return ActivityCreateResult.Conflict("not_found");

        var referenceErrors = await ValidateReferencesAsync(
            customerId, contacts, request.ResponsibleUserId, null, cancellationToken);
        if (referenceErrors.Count > 0) return ActivityCreateResult.Validation(referenceErrors);
        if (request.ResponsibleUserId is { } responsibleUserId &&
            await LockActiveMemberReferenceAsync(responsibleUserId, cancellationToken) is null)
            return ActivityCreateResult.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["responsibleUserId"] = ["The responsible user must be an active member."]
            });

        var activity = new Activity(customerId, request.Title!, request.Type, request.Status, request.StartsAtUtc,
            request.EndsAtUtc, request.Notes, request.Summary, request.Location, request.ResponsibleUserId,
            nowUtc, actorUserId, integrationId: null, creationOrigin: creationOrigin,
            coordinates: coordinates);
        db.Activities.Add(activity);
        foreach (var contactId in contacts)
            db.ActivityContacts.Add(ActivityContact.ForCustomer(activity.Id, contactId, customerId, customerId));

        if (saveChanges) await db.SaveChangesAsync(cancellationToken);
        return ActivityCreateResult.Success(activity, replayed: false);
    }

    public Task<Activity?> GetAsync(Guid customerId, Guid activityId, CancellationToken cancellationToken) =>
        LoadAsync(activityId, customerId, cancellationToken);

    public async Task<ActivityMutationResult> UpdateAsync(Guid customerId, Guid activityId, JsonObject patch,
        CustomerActor actor, string? ifMatch, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) return ActivityMutationResult.PreconditionRequired;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await customers.LockCustomerForContactAsync(customerId, cancellationToken) is null)
            return ActivityMutationResult.NotFound;

        var activity = await db.Activities.FromSqlInterpolated($"SELECT * FROM \"dictatia\".\"Activities\" WHERE \"Id\" = {activityId} AND \"CustomerId\" = {customerId} FOR UPDATE").SingleOrDefaultAsync(cancellationToken);
        if (activity is null) return ActivityMutationResult.NotFound;
        await db.Entry(activity).Collection(item => item.Contacts).LoadAsync(cancellationToken);
        if (!CustomerService.ETagMatches(activity.ConcurrencyToken, ifMatch)) return ActivityMutationResult.PreconditionFailed;

        var values = new ActivityPatchValues(activity);
        var errors = ApplyPatch(values, patch);
        if (errors.Count > 0) return ActivityMutationResult.Validation(errors);
        errors = ValidateValues(values.Title, values.Type, values.Status, values.StartsAtUtc, values.EndsAtUtc,
            values.Notes, values.Summary, values.Location, values.ResponsibleUserId, values.ContactIds, out var contacts);
        var coordinateErrors = ValidateCoordinates(values.Latitude, values.Longitude, out var coordinates);
        foreach (var error in coordinateErrors) errors[error.Key] = error.Value;
        if (errors.Count > 0) return ActivityMutationResult.Validation(errors);
        values.Latitude = coordinates?.Latitude;
        values.Longitude = coordinates?.Longitude;
        errors = await ValidateReferencesAsync(customerId, contacts, values.ResponsibleUserId, activity.ResponsibleUserId, cancellationToken);
        if (errors.Count > 0) return ActivityMutationResult.Validation(errors);

        var changed = !values.EqualsCurrent(activity) || !activity.Contacts.Select(link => link.ContactId).OrderBy(id => id).SequenceEqual(contacts.OrderBy(id => id));
        if (!changed)
        {
            await transaction.CommitAsync(cancellationToken);
            return ActivityMutationResult.Success(activity);
        }

        activity.ApplyUpdate(values.Title, values.Type, values.Status, values.StartsAtUtc, values.EndsAtUtc, values.Notes,
            values.Summary, values.Location, values.ResponsibleUserId, DateTime.UtcNow, actor.UserId, actor.IntegrationId, coordinates);
        if (!activity.Contacts.Select(link => link.ContactId).OrderBy(id => id).SequenceEqual(contacts.OrderBy(id => id)))
        {
            db.ActivityContacts.RemoveRange(activity.Contacts);
            foreach (var contactId in contacts)
                db.ActivityContacts.Add(ActivityContact.ForCustomer(activity.Id, contactId, customerId, customerId));
        }
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return ActivityMutationResult.Success(activity);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            return ActivityMutationResult.PreconditionFailed;
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            await transaction.RollbackAsync(cancellationToken);
            return ActivityMutationResult.Conflict("activity_reference_conflict");
        }
    }

    public async Task<ActivityMutationResult> DeleteAsync(Guid customerId, Guid activityId, string? ifMatch, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) return ActivityMutationResult.PreconditionRequired;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await customers.LockCustomerForContactAsync(customerId, cancellationToken) is null)
            return ActivityMutationResult.NotFound;
        var activity = await db.Activities.FromSqlInterpolated($"SELECT * FROM \"dictatia\".\"Activities\" WHERE \"Id\" = {activityId} AND \"CustomerId\" = {customerId} FOR UPDATE").SingleOrDefaultAsync(cancellationToken);
        if (activity is null) return ActivityMutationResult.NotFound;
        await db.Entry(activity).Collection(item => item.Contacts).LoadAsync(cancellationToken);
        if (!CustomerService.ETagMatches(activity.ConcurrencyToken, ifMatch)) return ActivityMutationResult.PreconditionFailed;
        if (await commitmentReferences.HasCommitmentsAsync(activityId, cancellationToken))
            return ActivityMutationResult.Conflict("activity_has_commitments");
        db.ActivityContacts.RemoveRange(activity.Contacts);
        db.Activities.Remove(activity);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return ActivityMutationResult.Success(activity);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            return ActivityMutationResult.PreconditionFailed;
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            await transaction.RollbackAsync(cancellationToken);
            return ActivityMutationResult.Conflict("activity_reference_conflict");
        }
    }

    private async Task<Activity?> LoadAsync(Guid activityId, Guid customerId, CancellationToken cancellationToken) =>
        await db.Activities.AsNoTracking().Include(activity => activity.Contacts)
            .SingleOrDefaultAsync(activity => activity.Id == activityId && activity.CustomerId == customerId, cancellationToken);

    private async Task<Dictionary<string, string[]>> ValidateReferencesAsync(Guid customerId, IReadOnlyList<Guid> contactIds,
        Guid? responsibleUserId, Guid? currentResponsibleUserId, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var owned = await contactReferences.GetOwnedContactIdsAsync(customerId, contactIds, cancellationToken);
        if (owned.Count != contactIds.Count)
            errors["contactIds"] = ["Every contact must belong to the activity customer."];
        if (responsibleUserId is { } requested && requested != currentResponsibleUserId &&
            !await db.Memberships.AsNoTracking().AnyAsync(item => item.UserId == requested && item.IsActive, cancellationToken))
            errors["responsibleUserId"] = ["The responsible user must be an active member."];
        return errors;
    }

    private Task<Membership?> LockActiveMemberReferenceAsync(Guid userId, CancellationToken cancellationToken) =>
        db.Memberships.FromSqlInterpolated($"""
                SELECT * FROM "dictatia"."Memberships"
                WHERE "InstanceId" = {Dictatia.Api.Identity.Domain.Instance.SingletonId}
                  AND "UserId" = {userId}
                  AND "IsActive" = TRUE
                FOR SHARE
                """)
            .SingleOrDefaultAsync(cancellationToken);

    private static Dictionary<string, string[]> ValidateValues(string? title, ActivityType type, ActivityStatus status, DateTime startsAtUtc,
        DateTime? endsAtUtc, string? notes, string? summary, string? location, Guid? responsibleUserId,
        IReadOnlyList<Guid>? requestedContacts, out IReadOnlyList<Guid> contacts)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        contacts = requestedContacts?.ToArray() ?? [];
        var normalizedTitle = title?.Trim() ?? string.Empty;
        if (normalizedTitle.Length is < 1 or > 200) errors["title"] = ["Title is required and must not exceed 200 characters."];
        if (!Enum.IsDefined(type)) errors["type"] = ["Type must be VISIT, CALL, EMAIL, MEETING or MESSAGE."];
        if (!Enum.IsDefined(status)) errors["status"] = ["Status must be PLANNED, COMPLETED or CANCELLED."];
        if (startsAtUtc == default) errors["startsAtUtc"] = ["StartsAtUtc is required."];
        if (endsAtUtc is not null && ToUtc(endsAtUtc.Value) < ToUtc(startsAtUtc)) errors["endsAtUtc"] = ["End date and time cannot be earlier than start date and time."];
        if (notes is not null && notes.Length > 20_000) errors["notes"] = ["Notes must not exceed 20000 characters."];
        if (summary is not null && summary.Length > 2_000) errors["summary"] = ["Summary must not exceed 2000 characters."];
        if (location is not null && location.Length > 500) errors["location"] = ["Location must not exceed 500 characters."];
        if (responsibleUserId == Guid.Empty) errors["responsibleUserId"] = ["ResponsibleUserId must be a valid UUID or null."];
        if (contacts.Count > 100) errors["contactIds"] = ["No more than 100 contacts may be associated."];
        if (contacts.Any(id => id == Guid.Empty)) errors["contactIds"] = ["Contact IDs must be valid UUIDs."];
        if (contacts.Count != contacts.Distinct().Count()) errors["contactIds"] = ["Contact IDs must be unique."];
        return errors;
    }

    private static Dictionary<string, string[]> ApplyPatch(ActivityPatchValues values, JsonObject patch)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var item in patch)
        {
            try
            {
                switch (item.Key)
                {
                    case "title": values.Title = ReadRequired<string>(item.Value, item.Key); break;
                    case "type": values.Type = ReadEnum<ActivityType>(item.Value, item.Key); break;
                    case "status": values.Status = ReadEnum<ActivityStatus>(item.Value, item.Key); break;
                    case "startsAtUtc": values.StartsAtUtc = ReadRequired<DateTime>(item.Value, item.Key); break;
                    case "endsAtUtc": values.EndsAtUtc = ReadNullableDateTime(item.Value); break;
                    case "notes": values.Notes = ReadNullable<string>(item.Value, item.Key); break;
                    case "summary": values.Summary = ReadNullable<string>(item.Value, item.Key); break;
                    case "location": values.Location = ReadNullable<string>(item.Value, item.Key); break;
                    case "coordinates":
                        if (TryReadCoordinates(item.Value, out var coordinates, out var coordinateError))
                        {
                            values.Latitude = coordinates?.Latitude;
                            values.Longitude = coordinates?.Longitude;
                        }
                        else errors[item.Key] = [coordinateError!];
                        break;
                    case "responsibleUserId": values.ResponsibleUserId = ReadNullableGuid(item.Value); break;
                    case "contactIds": values.ContactIds = ReadRequired<List<Guid>>(item.Value, item.Key); break;
                    case "customerId": errors[item.Key] = ["CustomerId is immutable."]; break;
                    default: errors[item.Key] = ["The field is not writable."]; break;
                }
            }
            catch (JsonException) { errors[item.Key] = ["The field has an invalid value."]; }
        }
        return errors;
    }

    private static T ReadRequired<T>(JsonNode? node, string name) => node is null || node.GetValueKind() == System.Text.Json.JsonValueKind.Null
        ? throw new JsonException(name) : JsonSerializer.Deserialize<T>(node.ToJsonString()) ?? throw new JsonException(name);
    private static T? ReadNullable<T>(JsonNode? node, string name) => node is null || node.GetValueKind() == System.Text.Json.JsonValueKind.Null ? default : JsonSerializer.Deserialize<T>(node.ToJsonString());
    private static DateTime? ReadNullableDateTime(JsonNode? node) => node is null || node.GetValueKind() == System.Text.Json.JsonValueKind.Null
        ? null
        : JsonSerializer.Deserialize<DateTime>(node.ToJsonString());
    private static Guid? ReadNullableGuid(JsonNode? node) => node is null || node.GetValueKind() == System.Text.Json.JsonValueKind.Null
        ? null
        : JsonSerializer.Deserialize<Guid>(node.ToJsonString());
    private static T ReadEnum<T>(JsonNode? node, string name) where T : struct, Enum
    {
        var value = ReadRequired<string>(node, name);
        return Enum.TryParse<T>(value, false, out var parsed) ? parsed : throw new JsonException(name);
    }

    private static Dictionary<string, string[]> ValidateCoordinates(decimal? latitude, decimal? longitude,
        out Wgs84CoordinatePair? coordinates)
    {
        coordinates = null;
        if (latitude is null && longitude is null) return [];
        if (latitude is null || longitude is null || !Wgs84CoordinatePair.TryCreate(latitude.Value, longitude.Value, out var normalized))
            return new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["coordinates"] = ["Coordinates must contain a complete WGS84 pair: latitude from -90 to 90 and longitude from -180 to 180."]
            };
        coordinates = normalized;
        return [];
    }

    private static bool TryReadCoordinates(JsonNode? node, out Wgs84CoordinatePair? coordinates, out string? error)
    {
        coordinates = null;
        error = null;
        if (node is null || node.GetValueKind() == System.Text.Json.JsonValueKind.Null) return true;
        if (node is not JsonObject pair || pair.Count != 2 ||
            !pair.TryGetPropertyValue("latitude", out var latitudeNode) || latitudeNode is null ||
            !pair.TryGetPropertyValue("longitude", out var longitudeNode) || longitudeNode is null)
        {
            error = "Coordinates must be null or an object containing latitude and longitude numbers.";
            return false;
        }

        try
        {
            var latitude = JsonSerializer.Deserialize<decimal>(latitudeNode.ToJsonString());
            var longitude = JsonSerializer.Deserialize<decimal>(longitudeNode.ToJsonString());
            if (!Wgs84CoordinatePair.TryCreate(latitude, longitude, out var normalized))
            {
                error = "Latitude must be between -90 and 90 and longitude between -180 and 180.";
                return false;
            }
            coordinates = normalized;
            return true;
        }
        catch (JsonException)
        {
            error = "Coordinates must contain finite decimal numbers.";
            return false;
        }
    }
    private static DateTime ToUtc(DateTime value) => value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime();

    public sealed record CreateActivityCommand(string? Title, ActivityType Type, ActivityStatus Status, DateTime StartsAtUtc, DateTime? EndsAtUtc,
        string? Notes, string? Summary, string? Location, Guid? ResponsibleUserId, IReadOnlyList<Guid>? ContactIds,
        decimal? Latitude = null, decimal? Longitude = null);

    private sealed class ActivityPatchValues(Activity activity)
    {
        public string Title { get; set; } = activity.Title;
        public ActivityType Type { get; set; } = activity.Type;
        public ActivityStatus Status { get; set; } = activity.Status;
        public DateTime StartsAtUtc { get; set; } = activity.StartsAtUtc;
        public DateTime? EndsAtUtc { get; set; } = activity.EndsAtUtc;
        public string? Notes { get; set; } = activity.Notes;
        public string? Summary { get; set; } = activity.Summary;
        public string? Location { get; set; } = activity.Location;
        public decimal? Latitude { get; set; } = activity.Latitude;
        public decimal? Longitude { get; set; } = activity.Longitude;
        public Guid? ResponsibleUserId { get; set; } = activity.ResponsibleUserId;
        public IReadOnlyList<Guid> ContactIds { get; set; } = activity.Contacts.Select(link => link.ContactId).ToArray();

        public bool EqualsCurrent(Activity value) => Title.Trim() == value.Title && Type == value.Type && Status == value.Status && StartsAtUtc == value.StartsAtUtc && EndsAtUtc == value.EndsAtUtc &&
            Notes == value.Notes && Summary == value.Summary && Location == value.Location && ResponsibleUserId == value.ResponsibleUserId &&
            Latitude == value.Latitude && Longitude == value.Longitude;
    }
}
