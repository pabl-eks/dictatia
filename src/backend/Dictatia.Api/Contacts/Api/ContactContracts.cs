using System.ComponentModel.DataAnnotations;

namespace Dictatia.Api.Contacts.Api;

public sealed record CreateContactRequest(
    [property: Required, StringLength(150, MinimumLength = 1)] string? Name,
    [property: StringLength(100)] string? Role,
    [property: StringLength(254), EmailAddress] string? Email,
    [property: StringLength(40)] string? Phone);

public sealed record ContactResponse(
    Guid Id,
    Guid CustomerId,
    [property: Required, StringLength(150, MinimumLength = 1)] string Name,
    [property: StringLength(100)] string? Role,
    [property: StringLength(254), EmailAddress] string? Email,
    [property: StringLength(40)] string? Phone,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    Guid? CreatedByUserId,
    Guid? CreatedByIntegrationId,
    Guid? UpdatedByUserId,
    Guid? UpdatedByIntegrationId);

public sealed record ContactListResponse(
    IReadOnlyList<ContactResponse> Items,
    int Page,
    int PageSize,
    int Total);
