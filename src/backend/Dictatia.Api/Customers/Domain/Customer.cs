using System.Text.RegularExpressions;

namespace Dictatia.Api.Customers.Domain;

public sealed class Customer
{
    private Customer() { }

    public Customer(
        string legalName,
        string? tradeName,
        string? taxIdentifier,
        string taxCountryCode,
        string? normalizedTaxIdentifier,
        string? email,
        string? phone,
        string? website,
        string? notes,
        DateTime nowUtc,
        Guid? userId,
        Guid? integrationId,
        Guid? id = null)
    {
        Id = id ?? Guid.NewGuid();
        LegalName = legalName;
        TradeName = tradeName;
        TaxIdentifier = taxIdentifier;
        TaxCountryCode = taxCountryCode;
        NormalizedLegalName = Regex.Replace(legalName.Trim().ToUpperInvariant(), "\\s+", " ", RegexOptions.CultureInvariant);
        NormalizedTaxIdentifier = normalizedTaxIdentifier;
        Email = email;
        Phone = phone;
        Website = website;
        Notes = notes;
        IsActive = true;
        CreatedAtUtc = UpdatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        CreatedByUserId = UpdatedByUserId = userId;
        CreatedByIntegrationId = UpdatedByIntegrationId = integrationId;
        ConcurrencyToken = Guid.NewGuid();
    }

    public Guid Id { get; private set; }
    public string LegalName { get; private set; } = string.Empty;
    public string? TradeName { get; private set; }
    public string? TaxIdentifier { get; private set; }
    public string TaxCountryCode { get; private set; } = "ES";
    public string NormalizedLegalName { get; private set; } = string.Empty;
    public string? NormalizedTaxIdentifier { get; private set; }
    public string? Email { get; private set; }
    public string? Phone { get; private set; }
    public string? Website { get; private set; }
    public string? Notes { get; private set; }
    public bool IsActive { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }
    public Guid? CreatedByUserId { get; private set; }
    public Guid? CreatedByIntegrationId { get; private set; }
    public Guid? UpdatedByUserId { get; private set; }
    public Guid? UpdatedByIntegrationId { get; private set; }
    public Guid ConcurrencyToken { get; private set; }
    public ICollection<CustomerAddress> Addresses { get; private set; } = new List<CustomerAddress>();
}

public sealed class CustomerAddress
{
    private CustomerAddress() { }

    public CustomerAddress(
        Guid customerId,
        string? label,
        string? addressLine1,
        string? addressLine2,
        string? addressLine3,
        string? postalCode,
        string? locality,
        string? province,
        string countryCode,
        bool isPrimary,
        DateTime nowUtc,
        Guid? userId,
        Guid? integrationId,
        Guid? id = null)
    {
        Id = id ?? Guid.NewGuid();
        CustomerId = customerId;
        Label = label;
        AddressLine1 = addressLine1;
        AddressLine2 = addressLine2;
        AddressLine3 = addressLine3;
        PostalCode = postalCode;
        Locality = locality;
        Province = province;
        CountryCode = countryCode;
        IsPrimary = isPrimary;
        CreatedAtUtc = UpdatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        CreatedByUserId = UpdatedByUserId = userId;
        CreatedByIntegrationId = UpdatedByIntegrationId = integrationId;
    }

    public Guid Id { get; private set; }
    public Guid CustomerId { get; private set; }
    public string? Label { get; private set; }
    public string? AddressLine1 { get; private set; }
    public string? AddressLine2 { get; private set; }
    public string? AddressLine3 { get; private set; }
    public string? PostalCode { get; private set; }
    public string? Locality { get; private set; }
    public string? Province { get; private set; }
    public string CountryCode { get; private set; } = "ES";
    public bool IsPrimary { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }
    public Guid? CreatedByUserId { get; private set; }
    public Guid? CreatedByIntegrationId { get; private set; }
    public Guid? UpdatedByUserId { get; private set; }
    public Guid? UpdatedByIntegrationId { get; private set; }
}

public sealed class CustomerCreationOperation
{
    private CustomerCreationOperation() { }

    public CustomerCreationOperation(string actorKind, Guid actorId, string key, string fingerprint, Guid customerId, DateTime nowUtc)
    {
        Id = Guid.NewGuid();
        ActorKind = actorKind;
        ActorId = actorId;
        Operation = "customer.create";
        IdempotencyKey = key;
        RequestFingerprint = fingerprint;
        CustomerId = customerId;
        CreatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        ExpiresAtUtc = CreatedAtUtc.AddDays(7);
    }

    public Guid Id { get; private set; }
    public string ActorKind { get; private set; } = string.Empty;
    public Guid ActorId { get; private set; }
    public string Operation { get; private set; } = "customer.create";
    public string IdempotencyKey { get; private set; } = string.Empty;
    public string RequestFingerprint { get; private set; } = string.Empty;
    public Guid CustomerId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
}
