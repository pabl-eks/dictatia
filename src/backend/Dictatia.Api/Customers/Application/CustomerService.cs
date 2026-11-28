using Dictatia.Api.Shared.Application;
using System.Net.Mail;
using Dictatia.Api.Activities.Application;
using Dictatia.Api.Customers.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Dictatia.Api.Shared.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Text.Json.Nodes;

namespace Dictatia.Api.Customers.Application;

public sealed record CustomerActor(string Kind, Guid Id, Guid? UserId, Guid? IntegrationId);
public sealed record CustomerCreateResult(Customer Customer, bool Replayed);

public interface ICustomerContactReferenceChecker
{
    Task<bool> HasContactsAsync(Guid customerId, CancellationToken cancellationToken);
}

public interface ICustomerCommitmentReferenceChecker
{
    Task<bool> HasCommitmentsAsync(Guid customerId, CancellationToken cancellationToken);
}

public interface ICustomerPrivateNoteReferenceChecker
{
    Task<bool> HasPrivateNotesAsync(Guid customerId, CancellationToken cancellationToken);
}

public sealed class CustomerService(DictatiaDbContext db, IdempotencyStore idempotency, ICustomerContactReferenceChecker contactReferences, ICustomerActivityReferenceChecker activityReferences, ICustomerCommitmentReferenceChecker commitmentReferences, ICustomerPrivateNoteReferenceChecker privateNoteReferences)
{

    internal async Task<bool> HasWorkspaceDataAsync(CancellationToken cancellationToken) =>
        await db.Customers.AnyAsync(cancellationToken) ||
        await db.CustomerAddresses.AnyAsync(cancellationToken) ||
        await db.CommercialGroups.AnyAsync(cancellationToken) ||
        await db.CustomerDeletionAudits.AnyAsync(cancellationToken);

    public async Task<(CustomerCreateResult? Result, Dictionary<string, string[]> Errors, string? ConflictCode)> CreateAsync(
        CreateCustomerCommand request,
        CustomerActor actor,
        string idempotencyKey,
        string fingerprint,
        CancellationToken cancellationToken)
    {
        var errors = Validate(request, out var normalized);
        if (errors.Count > 0) return (null, errors, null);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var now = DateTime.UtcNow;
            var operation = await idempotency.FindAsync(actor.Kind, actor.Id, "customer.create", null, idempotencyKey, cancellationToken);
            if (operation is not null && operation.ExpiresAtUtc > now)
            {
                await transaction.CommitAsync(cancellationToken);
                if (!string.Equals(operation.RequestFingerprint, fingerprint, StringComparison.Ordinal))
                    return (null, [], "customer_idempotency_conflict");
                var replay = await db.Customers.Include(customer => customer.Addresses).SingleOrDefaultAsync(customer => customer.Id == operation.CustomerId, cancellationToken);
                return replay is null
                    ? (null, [], "customer_idempotency_conflict")
                    : (new CustomerCreateResult(replay, true), [], null);
            }
            if (operation is not null) idempotency.Remove(operation);

            if (request.CommercialGroupId is { } requestedGroupId && await LockCommercialGroupAsync(requestedGroupId, cancellationToken) is null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return (null, new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["commercialGroupId"] = ["The commercial group was not found."]
                }, null);
            }

            var customer = new Customer(
                normalized.LegalName!, normalized.TradeName, normalized.TaxIdentifier, normalized.TaxCountryCode!, normalized.NormalizedTaxIdentifier,
                normalized.Email, normalized.Phone, normalized.Website, normalized.Notes, normalized.CommercialGroupId,
                now, actor.UserId, actor.IntegrationId);
            var addresses = normalized.Addresses!;
            foreach (var address in addresses)
            {
                var entity = new CustomerAddress(customer.Id, address.Label, address.AddressLine1, address.AddressLine2, address.AddressLine3,
                    address.PostalCode, address.Locality, address.Province, address.CountryCode!, address.IsPrimary, now, actor.UserId, actor.IntegrationId,
                    coordinates: address.Coordinates);
                customer.Addresses.Add(entity);
            }
            db.Customers.Add(customer);
            idempotency.Record(actor.Kind, actor.Id, "customer.create", idempotencyKey, fingerprint, customer.Id, null, null, now);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return (new CustomerCreateResult(customer, false), [], null);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            await transaction.RollbackAsync(cancellationToken);
            var operation = await idempotency.FindAsync(actor.Kind, actor.Id, "customer.create", null, idempotencyKey, cancellationToken);
            if (operation is not null)
            {
                if (!string.Equals(operation.RequestFingerprint, fingerprint, StringComparison.Ordinal)) return (null, [], "customer_idempotency_conflict");
                var replay = await db.Customers.Include(customer => customer.Addresses).SingleOrDefaultAsync(customer => customer.Id == operation.CustomerId, cancellationToken);
                if (replay is not null) return (new CustomerCreateResult(replay, true), [], null);
            }
            return (null, [], "customer_fiscal_identity_conflict");
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            await transaction.RollbackAsync(cancellationToken);
            return (null, new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["commercialGroupId"] = ["The commercial group was not found."]
            }, null);
        }
    }

    public Task<Customer?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        db.Customers.Include(customer => customer.Addresses).SingleOrDefaultAsync(customer => customer.Id == id, cancellationToken);

    public async Task<bool> LockCustomerReferenceAsync(Guid customerId, CancellationToken cancellationToken) =>
        await LockCustomerAsync(customerId, cancellationToken) is not null;

    public Task<bool> CustomerExistsAsync(Guid customerId, CancellationToken cancellationToken) =>
        db.Customers.AsNoTracking().AnyAsync(customer => customer.Id == customerId, cancellationToken);

    /// <summary>Composes current group membership into a query on the same scoped context.</summary>
    public IQueryable<Guid> CustomerIdsInCommercialGroup(Guid groupId) =>
        db.Customers.AsNoTracking().Where(customer => customer.CommercialGroupId == groupId)
            .Select(customer => customer.Id);

    public async Task<CoordinatedCreateResult> CreateForAiProposalInTransactionAsync(
        CreateCustomerCommand request, Guid confirmingUserId, CancellationToken cancellationToken)
    {
        var result = await CreateInTransactionAsync(request, confirmingUserId, DateTime.UtcNow,
            CustomerCreationOrigin.HUMAN_CONFIRMED_AI_PROPOSAL, saveChanges: true, cancellationToken);
        return new(result.Customer?.Id, result.Errors);
    }

    internal async Task<CoordinatedCreateResult> CreateForDemoDataInTransactionAsync(
        CreateCustomerCommand request, Guid administratorUserId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var result = await CreateInTransactionAsync(request, administratorUserId, nowUtc, CustomerCreationOrigin.STANDARD,
            saveChanges: false, cancellationToken);
        return new(result.Customer?.Id, result.Errors);
    }

    private async Task<(Customer? Customer, Dictionary<string, string[]> Errors)> CreateInTransactionAsync(
        CreateCustomerCommand request, Guid actorUserId, DateTime nowUtc, CustomerCreationOrigin creationOrigin,
        bool saveChanges, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Customer creation requires the caller's transaction.");
        if (actorUserId == Guid.Empty) throw new ArgumentException("An active user is required.", nameof(actorUserId));

        var errors = Validate(request, out var normalized);
        if (errors.Count > 0) return (null, errors);
        if (normalized.CommercialGroupId is { } groupId && await LockCommercialGroupAsync(groupId, cancellationToken) is null)
            return (null, new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["activity.newCustomer.commercialGroupId"] = ["The commercial group was not found."]
            });

        var customer = new Customer(normalized.LegalName!, normalized.TradeName, normalized.TaxIdentifier,
            normalized.TaxCountryCode!, normalized.NormalizedTaxIdentifier, normalized.Email, normalized.Phone,
            normalized.Website, normalized.Notes, normalized.CommercialGroupId, nowUtc, actorUserId, null,
            creationOrigin: creationOrigin);
        foreach (var address in normalized.Addresses!)
            customer.Addresses.Add(new CustomerAddress(customer.Id, address.Label, address.AddressLine1,
                address.AddressLine2, address.AddressLine3, address.PostalCode, address.Locality,
                address.Province, address.CountryCode!, address.IsPrimary, nowUtc, actorUserId, null,
                coordinates: address.Coordinates));
        db.Customers.Add(customer);
        if (saveChanges) await db.SaveChangesAsync(cancellationToken);
        return (customer, []);
    }

    public async Task<MutationResult> UpdateAsync(Guid id, JsonObject patch, CustomerActor actor, string? ifMatch, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) return MutationResult.PreconditionRequired;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var customer = await db.Customers.Include(item => item.Addresses).SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (customer is null) return MutationResult.NotFound;
        if (!ETagMatches(customer.ConcurrencyToken, ifMatch)) return MutationResult.PreconditionFailed;

        var values = new CustomerPatchValues(customer);
        var errors = ApplyCustomerPatch(values, patch);
        if (errors.Count > 0) return new MutationResult(null, errors, null);
        var validation = Validate(values, out var normalized);
        if (validation.Count > 0) return new MutationResult(null, validation, null);
        if (values.CommercialGroupId is { } requestedGroupId && requestedGroupId != customer.CommercialGroupId &&
            await LockCommercialGroupAsync(requestedGroupId, cancellationToken) is null)
            return new MutationResult(null, new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["commercialGroupId"] = ["The commercial group was not found."]
            }, null);
        if (values.EqualsCurrent(customer))
        {
            await transaction.CommitAsync(cancellationToken);
            return new MutationResult(customer, [], null);
        }

        customer.ApplyUpdate(normalized.LegalName!, normalized.TradeName, normalized.TaxIdentifier,
            normalized.TaxCountryCode!, normalized.NormalizedTaxIdentifier, normalized.Email, normalized.Phone,
            normalized.Website, normalized.Notes, normalized.CommercialGroupId, values.IsActive, DateTime.UtcNow, actor.UserId, actor.IntegrationId);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new MutationResult(customer, [], null);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            return MutationResult.PreconditionFailed;
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            await transaction.RollbackAsync(cancellationToken);
            return new MutationResult(null, [], "customer_fiscal_identity_conflict");
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            await transaction.RollbackAsync(cancellationToken);
            return new MutationResult(null, new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["commercialGroupId"] = ["The commercial group was not found."]
            }, null);
        }
    }

    public async Task<AddressMutationResult> CreateAddressAsync(Guid customerId, CreateAddressCommand request, CustomerActor actor,
        string? ifMatch, string idempotencyKey, string fingerprint, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) return AddressMutationResult.PreconditionRequired;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var customer = await LockCustomerAsync(customerId, cancellationToken);
        if (customer is null) return AddressMutationResult.NotFound;
        await db.Entry(customer).Collection(item => item.Addresses).LoadAsync(cancellationToken);
        var existingOperation = await idempotency.FindAsync(actor.Kind, actor.Id, "address.create", customerId, idempotencyKey, cancellationToken);
        if (existingOperation is not null && existingOperation.ExpiresAtUtc > DateTime.UtcNow)
        {
            if (!string.Equals(existingOperation.RequestFingerprint, fingerprint, StringComparison.Ordinal)) return AddressMutationResult.Conflict("customer_idempotency_conflict");
            var replayAddress = existingOperation.AddressId is { } addressId ? customer.Addresses.SingleOrDefault(item => item.Id == addressId) : null;
            if (replayAddress is null) return AddressMutationResult.Conflict("address_idempotency_conflict");
            await transaction.CommitAsync(cancellationToken);
            return new AddressMutationResult(replayAddress, customer, true, [], null);
        }
        if (existingOperation is not null) idempotency.Remove(existingOperation);

        if (!ETagMatches(customer.ConcurrencyToken, ifMatch)) return AddressMutationResult.PreconditionFailed;
        var errors = ValidateAddress(request, out var normalized);
        if (errors.Count > 0) return new AddressMutationResult(null, null, false, errors, null);
        if (normalized.IsPrimary)
            foreach (var address in customer.Addresses.Where(item => item.IsPrimary)) address.ApplyUpdate(address.Label, address.AddressLine1, address.AddressLine2, address.AddressLine3, address.PostalCode, address.Locality, address.Province, address.CountryCode, false, DateTime.UtcNow, actor.UserId, actor.IntegrationId);

        var entity = new CustomerAddress(customerId, normalized.Label, normalized.AddressLine1, normalized.AddressLine2, normalized.AddressLine3,
            normalized.PostalCode, normalized.Locality, normalized.Province, normalized.CountryCode!, normalized.IsPrimary,
            DateTime.UtcNow, actor.UserId, actor.IntegrationId, coordinates: normalized.Coordinates);
        db.CustomerAddresses.Add(entity);
        customer.Touch(DateTime.UtcNow, actor.UserId, actor.IntegrationId);
        idempotency.Record(actor.Kind, actor.Id, "address.create", idempotencyKey,
            fingerprint, customerId, customerId, entity.Id, DateTime.UtcNow);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new AddressMutationResult(entity, customer, false, [], null);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            await transaction.RollbackAsync(cancellationToken);
            return AddressMutationResult.Conflict("address_primary_conflict");
        }
    }

    public async Task<AddressMutationResult> UpdateAddressAsync(Guid customerId, Guid addressId, JsonObject patch, CustomerActor actor,
        string? ifMatch, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) return AddressMutationResult.PreconditionRequired;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var customer = await LockCustomerAsync(customerId, cancellationToken);
        if (customer is null) return AddressMutationResult.NotFound;
        await db.Entry(customer).Collection(item => item.Addresses).LoadAsync(cancellationToken);
        if (!ETagMatches(customer.ConcurrencyToken, ifMatch)) return AddressMutationResult.PreconditionFailed;
        var address = customer.Addresses.SingleOrDefault(item => item.Id == addressId);
        if (address is null) return AddressMutationResult.NotFound;
        var values = new AddressPatchValues(address);
        var errors = ApplyAddressPatch(values, patch);
        if (errors.Count > 0) return new AddressMutationResult(null, null, false, errors, null);
        var validation = ValidateAddress(values.ToCommand(), out var normalized);
        if (validation.Count > 0) return new AddressMutationResult(null, null, false, validation, null);
        values.Latitude = normalized.Coordinates?.Latitude;
        values.Longitude = normalized.Coordinates?.Longitude;
        if (values.EqualsCurrent(address))
        {
            await transaction.CommitAsync(cancellationToken);
            return new AddressMutationResult(address, customer, false, [], null);
        }
        try
        {
            if (normalized.IsPrimary)
            {
                var previousPrimaries = customer.Addresses.Where(item => item.Id != address.Id && item.IsPrimary).ToArray();
                foreach (var other in previousPrimaries)
                    other.ApplyUpdate(other.Label, other.AddressLine1, other.AddressLine2, other.AddressLine3, other.PostalCode, other.Locality, other.Province, other.CountryCode, false, DateTime.UtcNow, actor.UserId, actor.IntegrationId);
                if (previousPrimaries.Length > 0) await db.SaveChangesAsync(cancellationToken);
            }
            address.ApplyUpdate(normalized.Label, normalized.AddressLine1, normalized.AddressLine2, normalized.AddressLine3, normalized.PostalCode,
                normalized.Locality, normalized.Province, normalized.CountryCode!, normalized.IsPrimary, DateTime.UtcNow, actor.UserId, actor.IntegrationId,
                normalized.Coordinates);
            customer.Touch(DateTime.UtcNow, actor.UserId, actor.IntegrationId);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new AddressMutationResult(address, customer, false, [], null);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            return AddressMutationResult.PreconditionFailed;
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            await transaction.RollbackAsync(cancellationToken);
            return AddressMutationResult.Conflict("address_primary_conflict");
        }
    }

    public async Task<AddressMutationResult> DeleteAddressAsync(Guid customerId, Guid addressId, CustomerActor actor,
        string? ifMatch, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) return AddressMutationResult.PreconditionRequired;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var customer = await LockCustomerAsync(customerId, cancellationToken);
        if (customer is null) return AddressMutationResult.NotFound;
        await db.Entry(customer).Collection(item => item.Addresses).LoadAsync(cancellationToken);
        if (!ETagMatches(customer.ConcurrencyToken, ifMatch)) return AddressMutationResult.PreconditionFailed;
        var address = customer.Addresses.SingleOrDefault(item => item.Id == addressId);
        if (address is null) return AddressMutationResult.NotFound;
        db.CustomerAddresses.Remove(address);
        customer.Touch(DateTime.UtcNow, actor.UserId, actor.IntegrationId);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new AddressMutationResult(null, customer, false, [], null);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            return AddressMutationResult.PreconditionFailed;
        }
    }

    public async Task<CustomerDeletionResult> DeleteAsync(Guid customerId, CustomerActor actor, string? ifMatch, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) return CustomerDeletionResult.PreconditionRequired;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var customer = await LockCustomerAsync(customerId, cancellationToken);
        if (customer is null) return CustomerDeletionResult.NotFound;
        if (!ETagMatches(customer.ConcurrencyToken, ifMatch)) return CustomerDeletionResult.PreconditionFailed;

        if (await contactReferences.HasContactsAsync(customerId, cancellationToken))
            return CustomerDeletionResult.ContactReferenceConflict;
        if (await activityReferences.HasActivitiesAsync(customerId, cancellationToken))
            return CustomerDeletionResult.ActivityReferenceConflict;
        if (await commitmentReferences.HasCommitmentsAsync(customerId, cancellationToken))
            return CustomerDeletionResult.CommitmentReferenceConflict;
        if (await privateNoteReferences.HasPrivateNotesAsync(customerId, cancellationToken))
            return CustomerDeletionResult.PrivateNoteReferenceConflict;

        db.CustomerDeletionAudits.Add(new CustomerDeletionAudit(
            customer.Id,
            customer.LegalName,
            DateTime.UtcNow,
            actor.UserId ?? actor.Id));
        db.Customers.Remove(customer);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return CustomerDeletionResult.Success;
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            return CustomerDeletionResult.PreconditionFailed;
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            await transaction.RollbackAsync(cancellationToken);
            return CustomerDeletionResult.ProtectedReferenceConflict;
        }
    }

    public static bool ETagMatches(Guid token, string value) =>
        string.Equals($"\"{Convert.ToBase64String(token.ToByteArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_')}\"", value.Trim(), StringComparison.Ordinal);

    private async Task<Customer?> LockCustomerAsync(Guid customerId, CancellationToken cancellationToken) =>
        await db.Customers.FromSqlInterpolated($"SELECT * FROM \"dictatia\".\"Customers\" WHERE \"Id\" = {customerId} FOR UPDATE").SingleOrDefaultAsync(cancellationToken);

    private async Task<CommercialGroup?> LockCommercialGroupAsync(Guid groupId, CancellationToken cancellationToken) =>
        await db.CommercialGroups.FromSqlInterpolated($"SELECT * FROM \"dictatia\".\"CommercialGroups\" WHERE \"Id\" = {groupId} FOR UPDATE").SingleOrDefaultAsync(cancellationToken);

    private static Dictionary<string, string[]> ApplyCustomerPatch(CustomerPatchValues values, JsonObject patch)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var item in patch)
        {
            switch (item.Key)
            {
                case "legalName": if (ReadString(item.Value, out var legalName, errors, item.Key, required: true)) values.LegalName = legalName; break;
                case "tradeName": if (ReadNullableString(item.Value, out var tradeName, errors, item.Key)) values.TradeName = tradeName; break;
                case "taxIdentifier": if (ReadNullableString(item.Value, out var taxIdentifier, errors, item.Key)) values.TaxIdentifier = taxIdentifier; break;
                case "taxCountryCode": if (ReadString(item.Value, out var taxCountryCode, errors, item.Key, required: true)) values.TaxCountryCode = taxCountryCode; break;
                case "email": if (ReadNullableString(item.Value, out var email, errors, item.Key)) values.Email = email; break;
                case "phone": if (ReadNullableString(item.Value, out var phone, errors, item.Key)) values.Phone = phone; break;
                case "website": if (ReadNullableString(item.Value, out var website, errors, item.Key)) values.Website = website; break;
                case "notes": if (ReadNullableString(item.Value, out var notes, errors, item.Key)) values.Notes = notes; break;
                case "commercialGroupId": if (ReadNullableGuid(item.Value, out var commercialGroupId, errors, item.Key)) values.CommercialGroupId = commercialGroupId; break;
                case "isActive": if (ReadBoolean(item.Value, out var isActive, errors, item.Key)) values.IsActive = isActive; break;
                default: errors[item.Key] = ["The field is not writable."]; break;
            }
        }
        return errors;
    }

    private static Dictionary<string, string[]> ApplyAddressPatch(AddressPatchValues values, JsonObject patch)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var item in patch)
        {
            switch (item.Key)
            {
                case "label": if (ReadRequiredPatchString(item.Value, out var label, errors, item.Key)) values.Label = label; break;
                case "addressLine1": if (ReadRequiredPatchString(item.Value, out var addressLine1, errors, item.Key)) values.AddressLine1 = addressLine1; break;
                case "addressLine2": if (ReadNullableString(item.Value, out var addressLine2, errors, item.Key)) values.AddressLine2 = addressLine2; break;
                case "addressLine3": if (ReadNullableString(item.Value, out var addressLine3, errors, item.Key)) values.AddressLine3 = addressLine3; break;
                case "postalCode": if (ReadNullableString(item.Value, out var postalCode, errors, item.Key)) values.PostalCode = postalCode; break;
                case "locality": if (ReadNullableString(item.Value, out var locality, errors, item.Key)) values.Locality = locality; break;
                case "province": if (ReadNullableString(item.Value, out var province, errors, item.Key)) values.Province = province; break;
                case "countryCode": if (ReadNullableString(item.Value, out var countryCode, errors, item.Key)) values.CountryCode = countryCode; break;
                case "isPrimary": if (ReadBoolean(item.Value, out var isPrimary, errors, item.Key)) values.IsPrimary = isPrimary; break;
                case "coordinates":
                    if (ReadCoordinates(item.Value, out var coordinates, errors, item.Key))
                    {
                        values.Latitude = coordinates?.Latitude;
                        values.Longitude = coordinates?.Longitude;
                    }
                    break;
                default: errors[item.Key] = ["The field is not writable."]; break;
            }
        }
        return errors;
    }

    private static bool ReadCoordinates(JsonNode? node, out Wgs84CoordinatePair? coordinates,
        Dictionary<string, string[]> errors, string name)
    {
        coordinates = null;
        if (node is null || node.GetValueKind() == System.Text.Json.JsonValueKind.Null) return true;
        if (node is not JsonObject pair || pair.Count != 2 ||
            !pair.TryGetPropertyValue("latitude", out var latitudeNode) || latitudeNode is null ||
            !pair.TryGetPropertyValue("longitude", out var longitudeNode) || longitudeNode is null)
        {
            errors[name] = ["Coordinates must be null or an object containing latitude and longitude numbers."];
            return false;
        }

        try
        {
            var latitude = System.Text.Json.JsonSerializer.Deserialize<decimal>(latitudeNode.ToJsonString());
            var longitude = System.Text.Json.JsonSerializer.Deserialize<decimal>(longitudeNode.ToJsonString());
            if (!Wgs84CoordinatePair.TryCreate(latitude, longitude, out var normalized))
            {
                errors[name] = ["Latitude must be between -90 and 90 and longitude between -180 and 180."];
                return false;
            }

            coordinates = normalized;
            return true;
        }
        catch (System.Text.Json.JsonException)
        {
            errors[name] = ["Coordinates must contain finite decimal numbers."];
            return false;
        }
    }

    private static bool ReadString(JsonNode? node, out string value, Dictionary<string, string[]> errors, string name, bool required)
    {
        if (node is JsonValue json && json.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text)) { value = text; return true; }
        value = string.Empty;
        errors[name] = [required ? "The field is required and must be a string." : "The field must be a string."];
        return false;
    }

    private static bool ReadNullableString(JsonNode? node, out string? value, Dictionary<string, string[]> errors, string name)
    {
        if (node is null || node.GetValueKind() == System.Text.Json.JsonValueKind.Null) { value = null; return true; }
        if (node is JsonValue json && json.TryGetValue<string>(out var text)) { value = text; return true; }
        value = null;
        errors[name] = ["The field must be a string or null."];
        return false;
    }

    private static bool ReadRequiredPatchString(JsonNode? node, out string value, Dictionary<string, string[]> errors, string name)
    {
        if (node is JsonValue json && json.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text))
        {
            value = text;
            return true;
        }

        value = string.Empty;
        errors[name] = ["The field is required and cannot be empty."];
        return false;
    }

    private static bool ReadBoolean(JsonNode? node, out bool value, Dictionary<string, string[]> errors, string name)
    {
        if (node is JsonValue json && json.TryGetValue<bool>(out value)) return true;
        value = false;
        errors[name] = ["The field must be a boolean."];
        return false;
    }

    private static bool ReadNullableGuid(JsonNode? node, out Guid? value, Dictionary<string, string[]> errors, string name)
    {
        if (node is null || node.GetValueKind() == System.Text.Json.JsonValueKind.Null) { value = null; return true; }
        if (node is JsonValue json && json.TryGetValue<string>(out var text) && Guid.TryParse(text, out var parsed)) { value = parsed; return true; }
        value = null;
        errors[name] = ["The field must be a UUID or null."];
        return false;
    }

    private static Dictionary<string, string[]> Validate(CreateCustomerCommand request, out NormalizedCustomer normalized)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var legalName = CustomerNormalization.Optional(request.LegalName);
        if (legalName is null || legalName.Length is < 1 or > 100) errors["legalName"] = ["Legal name is required and must be 1 to 100 characters."];
        var tradeName = CustomerNormalization.Optional(request.TradeName);
        if (tradeName is not null && tradeName.Length > 100) errors["tradeName"] = ["Trade name is too long."];
        var taxCountry = (CustomerNormalization.Optional(request.TaxCountryCode) ?? "ES").ToUpperInvariant();
        if (taxCountry.Length != 2 || !CountryCatalog.IsKnown(taxCountry)) errors["taxCountryCode"] = ["Tax country code is not a known ISO alpha-2 code."];
        string? normalizedTax = null;
        var taxInput = CustomerNormalization.Optional(request.TaxIdentifier);
        if (taxInput is not null && taxInput.Length > 20) errors["taxIdentifier"] = ["Tax identifier is too long."];
        var taxError = CountryCatalog.IsKnown(taxCountry)
            ? CustomerNormalization.ValidateTaxIdentifier(request.TaxIdentifier, taxCountry, out normalizedTax)
            : null;
        if (!CountryCatalog.IsKnown(taxCountry)) normalizedTax = CustomerNormalization.NormalizeTaxIdentifier(request.TaxIdentifier, taxCountry);
        if (taxError is not null) errors[taxError] = ["The tax identifier has an invalid structural format."];
        var email = CustomerNormalization.Optional(request.Email);
        if (email is not null && (email.Length > 254 || !MailAddress.TryCreate(email, out _))) errors["email"] = ["Email is invalid."];
        var phone = CustomerNormalization.Optional(request.Phone);
        if (phone is not null && phone.Length > 32) errors["phone"] = ["Phone is too long."];
        var website = CustomerNormalization.Optional(request.Website);
        if (website is not null && (!Uri.TryCreate(website, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || website.Length > 255)) errors["website"] = ["Website must be an absolute HTTP or HTTPS URL."];
        var notes = CustomerNormalization.Optional(request.Notes);
        if (notes is not null && notes.Length > 4000) errors["notes"] = ["Notes are too long."];
        var addresses = request.Addresses ?? [];
        if (addresses.Count > 100) errors["addresses"] = ["At most 100 addresses are allowed."];
        var normalizedAddresses = new List<NormalizedAddress>();
        var primaryCount = 0;
        for (var index = 0; index < addresses.Count; index++)
        {
            var input = addresses[index];
            var country = (CustomerNormalization.Optional(input.CountryCode) ?? "ES").ToUpperInvariant();
            if (country.Length != 2 || !CountryCatalog.IsKnown(country)) errors[$"addresses[{index}].countryCode"] = ["Country code is not a known ISO alpha-2 code."];
            var label = CustomerNormalization.Optional(input.Label);
            var addressLine1 = CustomerNormalization.Optional(input.AddressLine1);
            if (label is null) errors[$"addresses[{index}].label"] = ["Label is required and must not be empty."];
            if (addressLine1 is null) errors[$"addresses[{index}].addressLine1"] = ["Address line 1 is required and must not be empty."];
            var fields = new[] { ("label", label, 80), ("addressLine1", addressLine1, 200), ("addressLine2", CustomerNormalization.Optional(input.AddressLine2), 200), ("addressLine3", CustomerNormalization.Optional(input.AddressLine3), 200), ("postalCode", CustomerNormalization.Optional(input.PostalCode), 32), ("locality", CustomerNormalization.Optional(input.Locality), 120), ("province", CustomerNormalization.Optional(input.Province), 120) };
            foreach (var (name, value, max) in fields)
                if (value is not null && value.Length > max) errors[$"addresses[{index}].{name}"] = [$"Value is too long."];
            var postal = CustomerNormalization.Optional(input.PostalCode);
            if (postal is not null && postal.Any(character => !(char.IsLetterOrDigit(character) || character is ' ' or '-'))) errors[$"addresses[{index}].postalCode"] = ["Postal code contains invalid characters."];
            var primary = input.IsPrimary ?? (index == 0);
            if (primary) primaryCount++;
            Wgs84CoordinatePair? coordinates = null;
            if (!TryNormalizeCoordinates(input.Latitude, input.Longitude, out coordinates))
                errors[$"addresses[{index}].coordinates"] = ["Coordinates must contain a complete WGS84 pair within the valid ranges."];
            normalizedAddresses.Add(new NormalizedAddress(
                label, addressLine1, CustomerNormalization.Optional(input.AddressLine2), CustomerNormalization.Optional(input.AddressLine3), postal,
                CustomerNormalization.Optional(input.Locality), CustomerNormalization.Optional(input.Province), country, primary, coordinates));
        }
        if (primaryCount > 1) errors["addresses"] = ["At most one initial address may be primary."];
        normalized = new NormalizedCustomer(legalName, tradeName, taxInput, taxCountry, normalizedTax, email, phone, website, notes, request.CommercialGroupId, normalizedAddresses);
        return errors;
    }

    private sealed record NormalizedCustomer(string? LegalName, string? TradeName, string? TaxIdentifier, string? TaxCountryCode, string? NormalizedTaxIdentifier, string? Email, string? Phone, string? Website, string? Notes, Guid? CommercialGroupId, IReadOnlyList<NormalizedAddress> Addresses);
    private sealed record NormalizedAddress(string? Label, string? AddressLine1, string? AddressLine2, string? AddressLine3, string? PostalCode, string? Locality, string? Province, string? CountryCode, bool IsPrimary, Wgs84CoordinatePair? Coordinates);

    private static Dictionary<string, string[]> Validate(CustomerPatchValues values, out NormalizedCustomer normalized) =>
        Validate(new CreateCustomerCommand(values.LegalName, values.TradeName, values.TaxIdentifier, values.TaxCountryCode,
            values.Email, values.Phone, values.Website, values.Notes, values.CommercialGroupId, null), out normalized);

    private static Dictionary<string, string[]> ValidateAddress(CreateAddressCommand request, out NormalizedAddress normalized)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var country = (CustomerNormalization.Optional(request.CountryCode) ?? "ES").ToUpperInvariant();
        if (country.Length != 2 || !CountryCatalog.IsKnown(country)) errors["countryCode"] = ["Country code is not a known ISO alpha-2 code."];
        var label = CustomerNormalization.Optional(request.Label);
        var addressLine1 = CustomerNormalization.Optional(request.AddressLine1);
        if (label is null) errors["label"] = ["Label is required and must not be empty."];
        if (addressLine1 is null) errors["addressLine1"] = ["Address line 1 is required and must not be empty."];
        var fields = new[] { ("label", label, 80), ("addressLine1", addressLine1, 200), ("addressLine2", CustomerNormalization.Optional(request.AddressLine2), 200), ("addressLine3", CustomerNormalization.Optional(request.AddressLine3), 200), ("postalCode", CustomerNormalization.Optional(request.PostalCode), 32), ("locality", CustomerNormalization.Optional(request.Locality), 120), ("province", CustomerNormalization.Optional(request.Province), 120) };
        foreach (var (name, value, max) in fields)
            if (value is not null && value.Trim().Length > max) errors[name] = ["Value is too long."];
        var postal = CustomerNormalization.Optional(request.PostalCode);
        if (postal is not null && postal.Any(character => !(char.IsLetterOrDigit(character) || character is ' ' or '-'))) errors["postalCode"] = ["Postal code contains invalid characters."];
        Wgs84CoordinatePair? coordinates = null;
        if (!TryNormalizeCoordinates(request.Latitude, request.Longitude, out coordinates))
            errors["coordinates"] = ["Coordinates must contain a complete WGS84 pair within the valid ranges."];
        normalized = new NormalizedAddress(label, addressLine1, CustomerNormalization.Optional(request.AddressLine2), CustomerNormalization.Optional(request.AddressLine3), postal, CustomerNormalization.Optional(request.Locality), CustomerNormalization.Optional(request.Province), country, request.IsPrimary ?? false, coordinates);
        return errors;
    }

    private static bool TryNormalizeCoordinates(decimal? latitude, decimal? longitude, out Wgs84CoordinatePair? coordinates)
    {
        coordinates = null;
        if (latitude is null && longitude is null) return true;
        if (latitude is null || longitude is null || !Wgs84CoordinatePair.TryCreate(latitude.Value, longitude.Value, out var normalized)) return false;
        coordinates = normalized;
        return true;
    }

    private sealed class CustomerPatchValues(Customer customer)
    {
        public string LegalName { get; set; } = customer.LegalName;
        public string? TradeName { get; set; } = customer.TradeName;
        public string? TaxIdentifier { get; set; } = customer.TaxIdentifier;
        public string TaxCountryCode { get; set; } = customer.TaxCountryCode;
        public string? Email { get; set; } = customer.Email;
        public string? Phone { get; set; } = customer.Phone;
        public string? Website { get; set; } = customer.Website;
        public string? Notes { get; set; } = customer.Notes;
        public Guid? CommercialGroupId { get; set; } = customer.CommercialGroupId;
        public bool IsActive { get; set; } = customer.IsActive;

        public bool EqualsCurrent(Customer value) => string.Equals(value.LegalName, CustomerNormalization.Optional(LegalName), StringComparison.Ordinal) &&
            string.Equals(value.TradeName, CustomerNormalization.Optional(TradeName), StringComparison.Ordinal) &&
            string.Equals(value.TaxIdentifier, CustomerNormalization.Optional(TaxIdentifier), StringComparison.Ordinal) &&
            string.Equals(value.TaxCountryCode, (CustomerNormalization.Optional(TaxCountryCode) ?? "ES").ToUpperInvariant(), StringComparison.Ordinal) &&
            string.Equals(value.Email, CustomerNormalization.Optional(Email), StringComparison.Ordinal) &&
            string.Equals(value.Phone, CustomerNormalization.Optional(Phone), StringComparison.Ordinal) &&
            string.Equals(value.Website, CustomerNormalization.Optional(Website), StringComparison.Ordinal) &&
            string.Equals(value.Notes, CustomerNormalization.Optional(Notes), StringComparison.Ordinal) && value.CommercialGroupId == CommercialGroupId && value.IsActive == IsActive;
    }

    private sealed class AddressPatchValues(CustomerAddress address)
    {
        public string? Label { get; set; } = address.Label;
        public string? AddressLine1 { get; set; } = address.AddressLine1;
        public string? AddressLine2 { get; set; } = address.AddressLine2;
        public string? AddressLine3 { get; set; } = address.AddressLine3;
        public string? PostalCode { get; set; } = address.PostalCode;
        public string? Locality { get; set; } = address.Locality;
        public string? Province { get; set; } = address.Province;
        public string? CountryCode { get; set; } = address.CountryCode;
        public bool IsPrimary { get; set; } = address.IsPrimary;
        public decimal? Latitude { get; set; } = address.Latitude;
        public decimal? Longitude { get; set; } = address.Longitude;

        public CreateAddressCommand ToCommand() => new(Label, AddressLine1, AddressLine2, AddressLine3, PostalCode, Locality, Province, CountryCode, IsPrimary, Latitude, Longitude);
        public bool EqualsCurrent(CustomerAddress value) => string.Equals(value.Label, CustomerNormalization.Optional(Label), StringComparison.Ordinal) &&
            string.Equals(value.AddressLine1, CustomerNormalization.Optional(AddressLine1), StringComparison.Ordinal) && string.Equals(value.AddressLine2, CustomerNormalization.Optional(AddressLine2), StringComparison.Ordinal) &&
            string.Equals(value.AddressLine3, CustomerNormalization.Optional(AddressLine3), StringComparison.Ordinal) && string.Equals(value.PostalCode, CustomerNormalization.Optional(PostalCode), StringComparison.Ordinal) &&
            string.Equals(value.Locality, CustomerNormalization.Optional(Locality), StringComparison.Ordinal) && string.Equals(value.Province, CustomerNormalization.Optional(Province), StringComparison.Ordinal) &&
            string.Equals(value.CountryCode, (CustomerNormalization.Optional(CountryCode) ?? "ES").ToUpperInvariant(), StringComparison.Ordinal) && value.IsPrimary == IsPrimary &&
            value.Latitude == Latitude && value.Longitude == Longitude;
    }
}

public sealed record MutationResult(Customer? Customer, Dictionary<string, string[]> Errors, string? ConflictCode)
{
    public static MutationResult NotFound => new(null, [], "not_found");
    public static MutationResult PreconditionRequired => new(null, [], "precondition_required");
    public static MutationResult PreconditionFailed => new(null, [], "precondition_failed");
}

public sealed record AddressMutationResult(CustomerAddress? Address, Customer? Customer, bool Replayed, Dictionary<string, string[]> Errors, string? ConflictCode)
{
    public static AddressMutationResult NotFound => new(null, null, false, [], "not_found");
    public static AddressMutationResult PreconditionRequired => new(null, null, false, [], "precondition_required");
    public static AddressMutationResult PreconditionFailed => new(null, null, false, [], "precondition_failed");
    public static AddressMutationResult Conflict(string code) => new(null, null, false, [], code);
}

public readonly record struct CustomerDeletionResult(string? ConflictCode)
{
    public static CustomerDeletionResult Success => new(null);
    public static CustomerDeletionResult NotFound => new("not_found");
    public static CustomerDeletionResult PreconditionRequired => new("precondition_required");
    public static CustomerDeletionResult PreconditionFailed => new("precondition_failed");
    public static CustomerDeletionResult ProtectedReferenceConflict => new("customer_protected_reference_conflict");
    public static CustomerDeletionResult ContactReferenceConflict => new("customer_has_contacts");
    public static CustomerDeletionResult ActivityReferenceConflict => new("customer_has_activities");
    public static CustomerDeletionResult CommitmentReferenceConflict => new("customer_has_commitments");
    public static CustomerDeletionResult PrivateNoteReferenceConflict => new("customer_has_private_notes");
}
