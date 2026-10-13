using System.Net.Mail;
using Dictatia.Api.Customers.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Dictatia.Api.Customers.Application;

public sealed record CustomerActor(string Kind, Guid Id, Guid? UserId, Guid? IntegrationId);
public sealed record CustomerCreateResult(Customer Customer, bool Replayed);

public sealed class CustomerService(DictatiaDbContext db)
{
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
            var operation = await db.CustomerCreationOperations.SingleOrDefaultAsync(
                item => item.ActorKind == actor.Kind && item.ActorId == actor.Id && item.Operation == "customer.create" && item.IdempotencyKey == idempotencyKey,
                cancellationToken);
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
            if (operation is not null) db.CustomerCreationOperations.Remove(operation);

            var customer = new Customer(
                normalized.LegalName!, normalized.TradeName, normalized.TaxIdentifier, normalized.TaxCountryCode!, normalized.NormalizedTaxIdentifier,
                normalized.Email, normalized.Phone, normalized.Website, normalized.Notes, now, actor.UserId, actor.IntegrationId);
            var addresses = normalized.Addresses!;
            foreach (var address in addresses)
            {
                var entity = new CustomerAddress(customer.Id, address.Label, address.AddressLine1, address.AddressLine2, address.AddressLine3,
                    address.PostalCode, address.Locality, address.Province, address.CountryCode!, address.IsPrimary, now, actor.UserId, actor.IntegrationId);
                customer.Addresses.Add(entity);
            }
            db.Customers.Add(customer);
            db.CustomerCreationOperations.Add(new CustomerCreationOperation(actor.Kind, actor.Id, idempotencyKey, fingerprint, customer.Id, now));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return (new CustomerCreateResult(customer, false), [], null);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            await transaction.RollbackAsync(cancellationToken);
            var operation = await db.CustomerCreationOperations.SingleOrDefaultAsync(
                item => item.ActorKind == actor.Kind && item.ActorId == actor.Id && item.Operation == "customer.create" && item.IdempotencyKey == idempotencyKey,
                cancellationToken);
            if (operation is not null)
            {
                if (!string.Equals(operation.RequestFingerprint, fingerprint, StringComparison.Ordinal)) return (null, [], "customer_idempotency_conflict");
                var replay = await db.Customers.Include(customer => customer.Addresses).SingleOrDefaultAsync(customer => customer.Id == operation.CustomerId, cancellationToken);
                if (replay is not null) return (new CustomerCreateResult(replay, true), [], null);
            }
            return (null, [], "customer_fiscal_identity_conflict");
        }
    }

    public Task<Customer?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        db.Customers.Include(customer => customer.Addresses).SingleOrDefaultAsync(customer => customer.Id == id, cancellationToken);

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
            var fields = new[] { ("label", input.Label, 50), ("addressLine1", input.AddressLine1, 50), ("addressLine2", input.AddressLine2, 50), ("addressLine3", input.AddressLine3, 50), ("postalCode", input.PostalCode, 10), ("locality", input.Locality, 50), ("province", input.Province, 50) };
            foreach (var (name, value, max) in fields)
                if (value is not null && value.Length > max) errors[$"addresses[{index}].{name}"] = [$"Value is too long."];
            var postal = CustomerNormalization.Optional(input.PostalCode);
            if (postal is not null && postal.Any(character => !(char.IsLetterOrDigit(character) || character is ' ' or '-'))) errors[$"addresses[{index}].postalCode"] = ["Postal code contains invalid characters."];
            var primary = input.IsPrimary ?? (index == 0);
            if (primary) primaryCount++;
            normalizedAddresses.Add(new NormalizedAddress(
                CustomerNormalization.Optional(input.Label), CustomerNormalization.Optional(input.AddressLine1), CustomerNormalization.Optional(input.AddressLine2), CustomerNormalization.Optional(input.AddressLine3), postal,
                CustomerNormalization.Optional(input.Locality), CustomerNormalization.Optional(input.Province), country, primary));
        }
        if (primaryCount > 1) errors["addresses"] = ["At most one initial address may be primary."];
        normalized = new NormalizedCustomer(legalName, tradeName, taxInput, taxCountry, normalizedTax, email, phone, website, notes, normalizedAddresses);
        return errors;
    }

    private sealed record NormalizedCustomer(string? LegalName, string? TradeName, string? TaxIdentifier, string? TaxCountryCode, string? NormalizedTaxIdentifier, string? Email, string? Phone, string? Website, string? Notes, IReadOnlyList<NormalizedAddress> Addresses);
    private sealed record NormalizedAddress(string? Label, string? AddressLine1, string? AddressLine2, string? AddressLine3, string? PostalCode, string? Locality, string? Province, string? CountryCode, bool IsPrimary);
}
