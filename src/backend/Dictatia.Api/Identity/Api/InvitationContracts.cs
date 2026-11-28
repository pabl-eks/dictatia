using System.ComponentModel.DataAnnotations;
using Dictatia.Api.Identity.Application;

namespace Dictatia.Api.Identity.Api;

public sealed record CreateInvitationRequest(
    [property: Required, EmailAddress, MaxLength(320)] string Email,
    [property: RegularExpression("^(en|es-ES)$")] string? PreferredLanguage = null);

public sealed record InvitationOtpRequest(
    [property: Required, EmailAddress, MaxLength(320)] string Email);

public sealed record InvitationRegistrationRequest(
    [property: Required, EmailAddress, MaxLength(320)] string Email,
    [property: Required, RegularExpression("^[0-9]{6}$")] string Code,
    [property: Required, MinLength(1), MaxLength(120)] string DisplayName,
    [property: Required, MinLength(PasswordPolicy.MinimumNewLength), MaxLength(PasswordPolicy.MaximumLength)] string Password);

public sealed record InvitationSummaryResponse(
    Guid Id,
    string Email,
    string PreferredLanguage,
    string Status,
    DateTime CreatedAtUtc,
    DateTime ExpiresAtUtc,
    DateTime? LastOtpAttemptAtUtc,
    string? LastOtpDeliveryStatus,
    DateTime? LastInvitationEmailAttemptAtUtc,
    string? LastInvitationEmailDeliveryStatus);

public sealed record InvitationEmailDeliveryResponse(
    Guid InvitationId,
    string Status,
    DateTime LastAttemptAtUtc);

public sealed record InvitationListResponse(
    IReadOnlyCollection<InvitationSummaryResponse> Items,
    int Page,
    int PageSize,
    int TotalCount);

public sealed record OtpRequestAcceptedResponse(string Message);

public sealed record UpdateUserStatusRequest(bool IsActive);

public sealed record AdminUserResponse(Guid Id, string Email, string DisplayName, string Role, bool IsActive);

public sealed record UserListResponse(
    IReadOnlyCollection<AdminUserResponse> Items,
    int Page,
    int PageSize,
    int TotalCount);
