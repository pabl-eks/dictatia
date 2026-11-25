using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Dictatia.Api.Shared.Domain;

namespace Dictatia.Api.Customers.Domain;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CustomerCreationOrigin
{
    STANDARD,
    HUMAN_CONFIRMED_AI_PROPOSAL
}

public sealed class Customer
{
    private Customer() { }

    public Customer(string legalName, string? tradeName, string? taxIdentifier, string taxCountryCode,
        string? normalizedTaxIdentifier, string? email, string? phone, string? website, string? notes,
        Guid? commercialGroupId, DateTime nowUtc, Guid? userId, Guid? integrationId, Guid? id = null,
        CustomerCreationOrigin creationOrigin = CustomerCreationOrigin.STANDARD)
    {
        Id = id ?? Guid.NewGuid();
        LegalName = legalName;
        TradeName = tradeName;
        TaxIdentifier = taxIdentifier;
        TaxCountryCode = taxCountryCode;
        NormalizedLegalName = NormalizeLegalName(legalName);
        SearchLegalName = NormalizeSearch(legalName)!;
        SearchTradeName = NormalizeSearch(tradeName);
        NormalizedTaxIdentifier = normalizedTaxIdentifier;
        Email = email;
        Phone = phone;
        Website = website;
        Notes = notes;
        CommercialGroupId = commercialGroupId;
        IsActive = true;
        CreationOrigin = RequireCreationOrigin(creationOrigin);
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
    public string SearchLegalName { get; private set; } = string.Empty;
    public string? SearchTradeName { get; private set; }
    public string? NormalizedTaxIdentifier { get; private set; }
    public string? Email { get; private set; }
    public string? Phone { get; private set; }
    public string? Website { get; private set; }
    public string? Notes { get; private set; }
    public Guid? CommercialGroupId { get; private set; }
    public bool IsActive { get; private set; }
    public CustomerCreationOrigin CreationOrigin { get; private set; } = CustomerCreationOrigin.STANDARD;
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }
    public Guid? CreatedByUserId { get; private set; }
    public Guid? CreatedByIntegrationId { get; private set; }
    public Guid? UpdatedByUserId { get; private set; }
    public Guid? UpdatedByIntegrationId { get; private set; }
    public Guid ConcurrencyToken { get; private set; }
    public ICollection<CustomerAddress> Addresses { get; private set; } = new List<CustomerAddress>();

    public void ApplyUpdate(string legalName, string? tradeName, string? taxIdentifier, string taxCountryCode,
        string? normalizedTaxIdentifier, string? email, string? phone, string? website, string? notes,
        Guid? commercialGroupId, bool isActive, DateTime nowUtc, Guid? userId, Guid? integrationId)
    {
        LegalName = legalName;
        TradeName = tradeName;
        TaxIdentifier = taxIdentifier;
        TaxCountryCode = taxCountryCode;
        NormalizedLegalName = NormalizeLegalName(legalName);
        SearchLegalName = NormalizeSearch(legalName)!;
        SearchTradeName = NormalizeSearch(tradeName);
        NormalizedTaxIdentifier = normalizedTaxIdentifier;
        Email = email;
        Phone = phone;
        Website = website;
        Notes = notes;
        CommercialGroupId = commercialGroupId;
        IsActive = isActive;
        Touch(nowUtc, userId, integrationId);
    }

    public void Touch(DateTime nowUtc, Guid? userId, Guid? integrationId)
    {
        UpdatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        UpdatedByUserId = userId;
        UpdatedByIntegrationId = integrationId;
        ConcurrencyToken = Guid.NewGuid();
    }

    private static string NormalizeLegalName(string value) =>
        Regex.Replace(value.Trim().ToUpperInvariant(), "\\s+", " ", RegexOptions.CultureInvariant);

    private static string? NormalizeSearch(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var formD = value.Trim().ToUpperInvariant().Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(formD.Length);
        foreach (var character in formD)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark) builder.Append(character);
        }
        return Regex.Replace(builder.ToString().Normalize(NormalizationForm.FormC), "\\s+", " ", RegexOptions.CultureInvariant);
    }

    private static CustomerCreationOrigin RequireCreationOrigin(CustomerCreationOrigin value) =>
        Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value));
}

public sealed class CustomerAddress
{
    private CustomerAddress() { }

    public CustomerAddress(Guid customerId, string? label, string? addressLine1, string? addressLine2, string? addressLine3,
        string? postalCode, string? locality, string? province, string countryCode, bool isPrimary, DateTime nowUtc,
        Guid? userId, Guid? integrationId, Guid? id = null, Wgs84CoordinatePair? coordinates = null)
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
        SetCoordinates(coordinates);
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
    public decimal? Latitude { get; private set; }
    public decimal? Longitude { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }
    public Guid? CreatedByUserId { get; private set; }
    public Guid? CreatedByIntegrationId { get; private set; }
    public Guid? UpdatedByUserId { get; private set; }
    public Guid? UpdatedByIntegrationId { get; private set; }

    public void ApplyUpdate(string? label, string? addressLine1, string? addressLine2, string? addressLine3,
        string? postalCode, string? locality, string? province, string countryCode, bool isPrimary,
        DateTime nowUtc, Guid? userId, Guid? integrationId)
    {
        Label = label;
        AddressLine1 = addressLine1;
        AddressLine2 = addressLine2;
        AddressLine3 = addressLine3;
        PostalCode = postalCode;
        Locality = locality;
        Province = province;
        CountryCode = countryCode;
        IsPrimary = isPrimary;
        UpdatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        UpdatedByUserId = userId;
        UpdatedByIntegrationId = integrationId;
    }

    public void ApplyUpdate(string? label, string? addressLine1, string? addressLine2, string? addressLine3,
        string? postalCode, string? locality, string? province, string countryCode, bool isPrimary,
        DateTime nowUtc, Guid? userId, Guid? integrationId, Wgs84CoordinatePair? coordinates)
    {
        ApplyUpdate(label, addressLine1, addressLine2, addressLine3, postalCode, locality, province,
            countryCode, isPrimary, nowUtc, userId, integrationId);
        SetCoordinates(coordinates);
    }

    private void SetCoordinates(Wgs84CoordinatePair? coordinates)
    {
        Latitude = coordinates?.Latitude;
        Longitude = coordinates?.Longitude;
    }
}

public sealed class CustomerCreationOperation
{
    private CustomerCreationOperation() { }

    public CustomerCreationOperation(string actorKind, Guid actorId, string operation, string key, string fingerprint,
        Guid? customerId, Guid? targetCustomerId, Guid? addressId, DateTime nowUtc)
    {
        Id = Guid.NewGuid();
        ActorKind = actorKind;
        ActorId = actorId;
        Operation = operation;
        IdempotencyKey = key;
        RequestFingerprint = fingerprint;
        CustomerId = customerId;
        TargetCustomerId = targetCustomerId;
        AddressId = addressId;
        CreatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        ExpiresAtUtc = CreatedAtUtc.AddDays(7);
    }

    public Guid Id { get; private set; }
    public string ActorKind { get; private set; } = string.Empty;
    public Guid ActorId { get; private set; }
    public string Operation { get; private set; } = string.Empty;
    public string IdempotencyKey { get; private set; } = string.Empty;
    public string RequestFingerprint { get; private set; } = string.Empty;
    public Guid? CustomerId { get; private set; }
    public Guid? TargetCustomerId { get; private set; }
    public Guid? AddressId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
}

public sealed class CommercialGroup
{
    private CommercialGroup() { }

    public CommercialGroup(string name, string? description, DateTime nowUtc,
        Guid? userId, Guid? integrationId, Guid? id = null)
    {
        Id = id ?? Guid.NewGuid();
        SetName(name);
        Description = description;
        CreatedAtUtc = UpdatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        CreatedByUserId = UpdatedByUserId = userId;
        CreatedByIntegrationId = UpdatedByIntegrationId = integrationId;
        ConcurrencyToken = Guid.NewGuid();
    }

    public Guid Id { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string NormalizedName { get; private set; } = string.Empty;
    public string? Description { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }
    public Guid? CreatedByUserId { get; private set; }
    public Guid? CreatedByIntegrationId { get; private set; }
    public Guid? UpdatedByUserId { get; private set; }
    public Guid? UpdatedByIntegrationId { get; private set; }
    public Guid ConcurrencyToken { get; private set; }

    public void ApplyUpdate(string name, string? description, DateTime nowUtc,
        Guid? userId, Guid? integrationId)
    {
        SetName(name);
        Description = description;
        UpdatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        UpdatedByUserId = userId;
        UpdatedByIntegrationId = integrationId;
        ConcurrencyToken = Guid.NewGuid();
    }

    private void SetName(string name)
    {
        Name = CommercialGroupNameNormalization.NormalizeDisplay(name);
        NormalizedName = CommercialGroupNameNormalization.NormalizeComparison(Name);
    }
}

public static class CommercialGroupNameNormalization
{
    public static string NormalizeDisplay(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var builder = new StringBuilder(value.Length);
        var pendingSpace = false;
        foreach (var character in value)
        {
            if (char.IsWhiteSpace(character))
            {
                if (builder.Length > 0) pendingSpace = true;
                continue;
            }

            if (pendingSpace) builder.Append(' ');
            builder.Append(character);
            pendingSpace = false;
        }

        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    public static string NormalizeComparison(string displayName) => displayName.ToUpperInvariant();
}

public sealed class CommercialGroupCreationOperation
{
    private CommercialGroupCreationOperation() { }

    public CommercialGroupCreationOperation(string actorKind, Guid actorId, string operation, string key,
        string fingerprint, Guid? groupId, DateTime nowUtc)
    {
        Id = Guid.NewGuid();
        ActorKind = actorKind;
        ActorId = actorId;
        Operation = operation;
        IdempotencyKey = key;
        RequestFingerprint = fingerprint;
        GroupId = groupId;
        CreatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        ExpiresAtUtc = CreatedAtUtc.AddDays(7);
    }

    public Guid Id { get; private set; }
    public string ActorKind { get; private set; } = string.Empty;
    public Guid ActorId { get; private set; }
    public string Operation { get; private set; } = string.Empty;
    public string IdempotencyKey { get; private set; } = string.Empty;
    public string RequestFingerprint { get; private set; } = string.Empty;
    public Guid? GroupId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
}

public sealed class CustomerDeletionAudit
{
    private CustomerDeletionAudit() { }

    public CustomerDeletionAudit(Guid customerId, string legalName, DateTime deletedAtUtc, Guid deletedByUserId)
    {
        CustomerId = customerId;
        LegalName = legalName;
        DeletedAtUtc = DateTime.SpecifyKind(deletedAtUtc, DateTimeKind.Utc);
        DeletedByUserId = deletedByUserId;
    }

    public Guid CustomerId { get; private set; }
    public string LegalName { get; private set; } = string.Empty;
    public DateTime DeletedAtUtc { get; private set; }
    public Guid? DeletedByUserId { get; private set; }
}
