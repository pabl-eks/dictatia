namespace Dictatia.Api.Customers.Api;

public sealed record CreateCommercialGroupRequest(string? Name, string? Description);

public sealed record CommercialGroupResponse(
    Guid Id,
    string Name,
    string? Description,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    Guid? CreatedByUserId,
    Guid? CreatedByIntegrationId,
    Guid? UpdatedByUserId,
    Guid? UpdatedByIntegrationId);

public sealed record CommercialGroupListResponse(
    IReadOnlyList<CommercialGroupResponse> Items,
    int Page,
    int PageSize,
    int Total);
