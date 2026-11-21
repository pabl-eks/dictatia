namespace Dictatia.Api.Customers.Application;

public sealed record CreateCustomerCommand(
    string? LegalName,
    string? TradeName,
    string? TaxIdentifier,
    string? TaxCountryCode,
    string? Email,
    string? Phone,
    string? Website,
    string? Notes,
    Guid? CommercialGroupId,
    IReadOnlyList<CreateAddressCommand>? Addresses);

public sealed record CreateAddressCommand(
    string? Label,
    string? AddressLine1,
    string? AddressLine2,
    string? AddressLine3,
    string? PostalCode,
    string? Locality,
    string? Province,
    string? CountryCode,
    bool? IsPrimary,
    decimal? Latitude = null,
    decimal? Longitude = null);
