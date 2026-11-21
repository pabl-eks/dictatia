using Dictatia.Api.Activities.Domain;

namespace Dictatia.Api.Maps.Api;

public sealed record MapCoordinates(decimal Latitude, decimal Longitude);

public sealed record MapCustomerAddressItem(
    Guid AddressId,
    Guid CustomerId,
    string LegalName,
    string? TradeName,
    MapCoordinates Coordinates);

public sealed record MapCustomerListResponse(
    IReadOnlyList<MapCustomerAddressItem> Items,
    string? NextCursor,
    bool HasMore);

public sealed record MapCustomerExtentResponse(MapCoordinateBounds? Bounds);
public sealed record MapCoordinateBounds(MapCoordinates SouthWest, MapCoordinates NorthEast);

public sealed record MapVisitItem(
    Guid ActivityId,
    Guid CustomerId,
    string CustomerLegalName,
    string Title,
    ActivityStatus Status,
    DateTime StartsAtUtc,
    MapCoordinates Coordinates);

public sealed record MapVisitListResponse(
    IReadOnlyList<MapVisitItem> Items,
    string? NextCursor,
    bool HasMore);
