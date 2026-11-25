using Dictatia.Api.Customers.Application;
using Dictatia.Api.Customers.Domain;

namespace Dictatia.Api.Customers.Api;

public sealed record CreateCustomerRequest(
    string? LegalName,
    string? TradeName,
    string? TaxIdentifier,
    string? TaxCountryCode,
    string? Email,
    string? Phone,
    string? Website,
    string? Notes,
    Guid? CommercialGroupId,
    IReadOnlyList<CreateCustomerAddressRequest>? Addresses);

public sealed record CreateCustomerAddressRequest(
    string? Label,
    string? AddressLine1,
    string? AddressLine2,
    string? AddressLine3,
    string? PostalCode,
    string? Locality,
    string? Province,
    string? CountryCode,
    bool? IsPrimary,
    CoordinatesRequest? Coordinates = null);

public sealed record CoordinatesRequest
{
    public required decimal Latitude { get; init; }
    public required decimal Longitude { get; init; }
}
public sealed record CoordinatesResponse(decimal Latitude, decimal Longitude);

public sealed record AddressSuggestionRequest(string? Text, string? CountryCode);
public sealed record AddressSuggestionListResponse(IReadOnlyList<AddressSuggestionResponse> Items);
public sealed record AddressSuggestionResponse(
    string FormattedAddress,
    string AddressLine1,
    string? AddressLine2,
    string? AddressLine3,
    string? PostalCode,
    string? Locality,
    string? Province,
    string CountryCode,
    CoordinatesResponse Coordinates);

public sealed record CustomerResponse(
    Guid Id, string LegalName, string? TradeName, string? TaxIdentifier, string TaxCountryCode,
    string? Email, string? Phone, string? Website, string? Notes, bool IsActive,
    CustomerCreationOrigin CreationOrigin,
    Guid? CommercialGroupId,
    DateTime CreatedAtUtc, DateTime UpdatedAtUtc, Guid? CreatedByUserId, Guid? CreatedByIntegrationId,
    Guid? UpdatedByUserId, Guid? UpdatedByIntegrationId, string? CreatedByUserDisplayName,
    string? CreatedByIntegrationName, string? UpdatedByUserDisplayName, string? UpdatedByIntegrationName,
    IReadOnlyList<CustomerAddressResponse> Addresses);

public sealed record CustomerListResponse(IReadOnlyList<CustomerListItem> Items, int Page, int PageSize, int Total);

public sealed record DuplicateCandidateResponse(Guid Id, string LegalName, string? TradeName, string? TaxIdentifier,
    string TaxCountryCode, bool IsActive, double Relevance);

public sealed record CustomerAddressResponse(
    Guid Id, Guid CustomerId, string? Label, string? AddressLine1, string? AddressLine2, string? AddressLine3,
    string? PostalCode, string? Locality, string? Province, string CountryCode, bool IsPrimary,
    CoordinatesResponse? Coordinates,
    DateTime CreatedAtUtc, DateTime UpdatedAtUtc, Guid? CreatedByUserId, Guid? CreatedByIntegrationId,
    Guid? UpdatedByUserId, Guid? UpdatedByIntegrationId);

public sealed record CountryReferenceResponse(string Code, string Name);
