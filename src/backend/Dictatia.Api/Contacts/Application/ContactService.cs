using System.Net.Mail;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dictatia.Api.Activities.Application;
using Dictatia.Api.Contacts.Domain;
using Dictatia.Api.Customers.Application;
using Dictatia.Api.Customers.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Dictatia.Api.Contacts.Application;

public sealed record ContactListQuery(string? Query, int Page, int PageSize);

public sealed record ContactListResult(IReadOnlyList<Contact> Items, int Page, int PageSize, int Total);

public sealed record ContactCreateResult(
    Contact? Contact,
    bool Replayed,
    Dictionary<string, string[]> Errors,
    string? ConflictCode)
{
    public static ContactCreateResult Validation(Dictionary<string, string[]> errors) => new(null, false, errors, null);
    public static ContactCreateResult Conflict(string code) => new(null, false, [], code);
    public static ContactCreateResult Created(Contact contact, bool replayed) => new(contact, replayed, [], null);
}

public sealed record ContactMutationResult(
    Contact? Contact,
    Dictionary<string, string[]> Errors,
    string? ConflictCode)
{
    public static ContactMutationResult NotFound => new(null, [], "not_found");
    public static ContactMutationResult PreconditionRequired => new(null, [], "precondition_required");
    public static ContactMutationResult PreconditionFailed => new(null, [], "precondition_failed");
    public static ContactMutationResult Conflict(string code) => new(null, [], code);
    public static ContactMutationResult Validation(Dictionary<string, string[]> errors) => new(null, errors, null);
    public static ContactMutationResult Success(Contact contact) => new(contact, [], null);
}

public sealed class ContactService(DictatiaDbContext db, CustomerService customers, IContactActivityReferenceChecker activityReferences)
{
    private const string CreateOperation = "contact.create";

    public async Task<ContactCreateResult> CreateAsync(
        Guid customerId,
        string? name,
        string? role,
        string? email,
        string? phone,
        CustomerActor actor,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var errors = Validate(name, role, email, phone, out var normalized);
        if (errors.Count > 0) return ContactCreateResult.Validation(errors);
        var normalizedFingerprint = CanonicalJson.Fingerprint(JsonSerializer.SerializeToDocument(new
        {
            name = normalized.Name,
            role = normalized.Role,
            email = normalized.Email,
            phone = normalized.Phone
        }));

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var customer = await customers.LockCustomerForContactAsync(customerId, cancellationToken);
        if (customer is null) return ContactCreateResult.Conflict("not_found");

        var now = DateTime.UtcNow;
        var existing = await db.CustomerCreationOperations.SingleOrDefaultAsync(operation =>
            operation.ActorKind == actor.Kind && operation.ActorId == actor.Id &&
            operation.Operation == CreateOperation && operation.TargetCustomerId == customerId &&
            operation.IdempotencyKey == idempotencyKey, cancellationToken);
        if (existing is not null && existing.ExpiresAtUtc > now)
        {
            if (!string.Equals(existing.RequestFingerprint, normalizedFingerprint, StringComparison.Ordinal))
                return ContactCreateResult.Conflict("idempotency_conflict");

            var replay = existing.CustomerId is { } contactId
                ? await db.Contacts.SingleOrDefaultAsync(contact => contact.Id == contactId && contact.CustomerId == customerId, cancellationToken)
                : null;
            if (replay is null) return ContactCreateResult.Conflict("idempotency_conflict");
            await transaction.CommitAsync(cancellationToken);
            return ContactCreateResult.Created(replay, true);
        }

        if (existing is not null) db.CustomerCreationOperations.Remove(existing);
        var contact = new Contact(customerId, normalized.Name!, normalized.Role, normalized.Email, normalized.Phone,
            now, actor.UserId, actor.IntegrationId);
        db.Contacts.Add(contact);
        db.CustomerCreationOperations.Add(new CustomerCreationOperation(
            actor.Kind, actor.Id, CreateOperation, idempotencyKey, normalizedFingerprint, contact.Id, customerId, null, now));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return ContactCreateResult.Created(contact, false);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            await transaction.RollbackAsync(cancellationToken);
            var replayOperation = await db.CustomerCreationOperations.SingleOrDefaultAsync(operation =>
                operation.ActorKind == actor.Kind && operation.ActorId == actor.Id &&
                operation.Operation == CreateOperation && operation.TargetCustomerId == customerId &&
                operation.IdempotencyKey == idempotencyKey, cancellationToken);
            if (replayOperation is not null && string.Equals(replayOperation.RequestFingerprint, normalizedFingerprint, StringComparison.Ordinal) && replayOperation.CustomerId is { } replayId)
            {
                var replay = await db.Contacts.SingleOrDefaultAsync(item => item.Id == replayId && item.CustomerId == customerId, cancellationToken);
                if (replay is not null) return ContactCreateResult.Created(replay, true);
            }
            return ContactCreateResult.Conflict("idempotency_conflict");
        }
    }

    internal async Task<ContactCreateResult> CreateForDemoDataInTransactionAsync(
        Guid customerId, string? name, string? role, string? email, string? phone,
        Guid administratorUserId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Demo Contact creation requires the seed transaction.");
        if (administratorUserId == Guid.Empty)
            return ContactCreateResult.Conflict("contact_reference_not_found");

        var errors = Validate(name, role, email, phone, out var normalized);
        if (errors.Count > 0) return ContactCreateResult.Validation(errors);
        if (await customers.LockCustomerForContactAsync(customerId, cancellationToken) is null)
            return ContactCreateResult.Conflict("not_found");

        var contact = new Contact(customerId, normalized.Name!, normalized.Role, normalized.Email, normalized.Phone,
            nowUtc, administratorUserId, integrationId: null);
        db.Contacts.Add(contact);
        return ContactCreateResult.Created(contact, replayed: false);
    }

    public async Task<ContactListResult> ListAsync(Guid customerId, ContactListQuery request, CancellationToken cancellationToken)
    {
        if (!await customers.CustomerExistsAsync(customerId, cancellationToken))
            return new ContactListResult([], request.Page, request.PageSize, -1);

        var query = db.Contacts.AsNoTracking().Where(contact => contact.CustomerId == customerId);
        var normalizedQuery = Contact.NormalizeOptional(request.Query);
        if (!string.IsNullOrWhiteSpace(normalizedQuery))
        {
            var pattern = $"%{EscapeLike(normalizedQuery)}%";
            query = query.Where(contact => EF.Functions.ILike(contact.Name, pattern) ||
                EF.Functions.ILike(contact.Email ?? string.Empty, pattern));
        }

        var total = await query.CountAsync(cancellationToken);
        var items = await query.OrderBy(contact => contact.Name).ThenBy(contact => contact.Id)
            .Skip((request.Page - 1) * request.PageSize).Take(request.PageSize)
            .ToListAsync(cancellationToken);
        return new ContactListResult(items, request.Page, request.PageSize, total);
    }

    public Task<Contact?> GetAsync(Guid customerId, Guid contactId, CancellationToken cancellationToken) =>
        db.Contacts.AsNoTracking().SingleOrDefaultAsync(contact => contact.Id == contactId && contact.CustomerId == customerId, cancellationToken);

    public async Task<ContactMutationResult> UpdateAsync(Guid customerId, Guid contactId, JsonObject patch,
        CustomerActor actor, string? ifMatch, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) return ContactMutationResult.PreconditionRequired;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await customers.LockCustomerForContactAsync(customerId, cancellationToken) is null)
            return ContactMutationResult.NotFound;
        var contact = await db.Contacts.FromSqlInterpolated($"SELECT * FROM \"dictatia\".\"Contacts\" WHERE \"Id\" = {contactId} FOR UPDATE").SingleOrDefaultAsync(cancellationToken);
        if (contact is null || contact.CustomerId != customerId) return ContactMutationResult.NotFound;
        if (!CustomerService.ETagMatches(contact.ConcurrencyToken, ifMatch)) return ContactMutationResult.PreconditionFailed;

        var values = new ContactPatchValues(contact);
        var errors = ApplyPatch(values, patch);
        if (errors.Count > 0) return ContactMutationResult.Validation(errors);
        var validation = Validate(values.Name, values.Role, values.Email, values.Phone, out var normalized);
        if (validation.Count > 0) return ContactMutationResult.Validation(validation);
        if (values.EqualsCurrent(contact))
        {
            await transaction.CommitAsync(cancellationToken);
            return ContactMutationResult.Success(contact);
        }

        contact.ApplyUpdate(normalized.Name!, normalized.Role, normalized.Email, normalized.Phone,
            DateTime.UtcNow, actor.UserId, actor.IntegrationId);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return ContactMutationResult.Success(contact);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            return ContactMutationResult.PreconditionFailed;
        }
    }

    public async Task<ContactMutationResult> DeleteAsync(Guid customerId, Guid contactId,
        string? ifMatch, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) return ContactMutationResult.PreconditionRequired;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await customers.LockCustomerForContactAsync(customerId, cancellationToken) is null)
            return ContactMutationResult.NotFound;
        var contact = await db.Contacts.FromSqlInterpolated($"SELECT * FROM \"dictatia\".\"Contacts\" WHERE \"Id\" = {contactId} FOR UPDATE").SingleOrDefaultAsync(cancellationToken);
        if (contact is null || contact.CustomerId != customerId) return ContactMutationResult.NotFound;
        if (!CustomerService.ETagMatches(contact.ConcurrencyToken, ifMatch)) return ContactMutationResult.PreconditionFailed;
        if (await activityReferences.HasActivitiesAsync(contactId, cancellationToken)) return ContactMutationResult.Conflict("contact_has_activities");
        db.Contacts.Remove(contact);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return ContactMutationResult.Success(contact);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            return ContactMutationResult.PreconditionFailed;
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            await transaction.RollbackAsync(cancellationToken);
            return ContactMutationResult.Conflict("contact_has_activities");
        }
    }

    private static Dictionary<string, string[]> Validate(string? name, string? role, string? email, string? phone, out NormalizedContact normalized)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var normalizedName = name is null ? string.Empty : Contact.NormalizeName(name);
        var normalizedRole = Contact.NormalizeOptional(role);
        var normalizedEmail = Contact.NormalizeOptional(email);
        var normalizedPhone = Contact.NormalizeOptional(phone);
        if (normalizedName.Length is < 1 or > 150) errors["name"] = ["Name is required and must be 1 to 150 characters after normalization."];
        if (normalizedRole is not null && normalizedRole.Length > 100) errors["role"] = ["Role must not exceed 100 characters."];
        if (normalizedEmail is not null && (normalizedEmail.Length > 254 || !MailAddress.TryCreate(normalizedEmail, out _))) errors["email"] = ["Email is invalid."];
        if (normalizedPhone is not null && normalizedPhone.Length > 40) errors["phone"] = ["Phone must not exceed 40 characters."];
        normalized = new NormalizedContact(normalizedName, normalizedRole, normalizedEmail, normalizedPhone);
        return errors;
    }

    private static Dictionary<string, string[]> ApplyPatch(ContactPatchValues values, JsonObject patch)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var item in patch)
        {
            switch (item.Key)
            {
                case "name":
                    if (ReadRequiredString(item.Value, out var name, errors, item.Key)) values.Name = name;
                    break;
                case "role":
                    if (ReadNullableString(item.Value, out var role, errors, item.Key)) values.Role = role;
                    break;
                case "email":
                    if (ReadNullableString(item.Value, out var email, errors, item.Key)) values.Email = email;
                    break;
                case "phone":
                    if (ReadNullableString(item.Value, out var phone, errors, item.Key)) values.Phone = phone;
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
        if (node is JsonValue json && json.TryGetValue<string>(out var text) && text is not null)
        {
            value = text;
            return true;
        }
        value = string.Empty;
        errors[name] = ["The field is required and must be a string."];
        return false;
    }

    private static bool ReadNullableString(JsonNode? node, out string? value, Dictionary<string, string[]> errors, string name)
    {
        if (node is null || node.GetValueKind() == System.Text.Json.JsonValueKind.Null)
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

    private static string EscapeLike(string value) => value
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("%", "\\%", StringComparison.Ordinal)
        .Replace("_", "\\_", StringComparison.Ordinal);

    private sealed record NormalizedContact(string Name, string? Role, string? Email, string? Phone);

    private sealed class ContactPatchValues(Contact contact)
    {
        public string Name { get; set; } = contact.Name;
        public string? Role { get; set; } = contact.Role;
        public string? Email { get; set; } = contact.Email;
        public string? Phone { get; set; } = contact.Phone;

        public bool EqualsCurrent(Contact value) =>
            string.Equals(value.Name, Contact.NormalizeName(Name), StringComparison.Ordinal) &&
            string.Equals(value.Role, Contact.NormalizeOptional(Role), StringComparison.Ordinal) &&
            string.Equals(value.Email, Contact.NormalizeOptional(Email), StringComparison.Ordinal) &&
            string.Equals(value.Phone, Contact.NormalizeOptional(Phone), StringComparison.Ordinal);
    }
}
