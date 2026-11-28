using Dictatia.Api.Maps.Application;

namespace Dictatia.Api.Maps.Api;

public sealed record MapCustomerListResponse(
    IReadOnlyList<MapCustomerAddressItem> Items,
    string? NextCursor,
    bool HasMore);

public sealed record MapCustomerExtentResponse(MapCoordinateBounds? Bounds);
public sealed record MapCoordinateBounds(MapCoordinates SouthWest, MapCoordinates NorthEast);

public sealed record MapVisitListResponse(
    IReadOnlyList<MapVisitItem> Items,
    string? NextCursor,
    bool HasMore);
