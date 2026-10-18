namespace Dictatia.Api.Identity.Api;

public sealed record ActiveUserResponse(Guid Id, string DisplayName, string Email);

public sealed record ActiveUserListResponse(
    IReadOnlyCollection<ActiveUserResponse> Items,
    int Page,
    int PageSize,
    int TotalCount);
