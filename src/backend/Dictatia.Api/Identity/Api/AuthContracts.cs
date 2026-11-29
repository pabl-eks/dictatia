using System.ComponentModel.DataAnnotations;
using Dictatia.Api.Identity.Application;

namespace Dictatia.Api.Identity.Api;

public sealed record BootstrapRequest(
    [property: Required, EmailAddress, MaxLength(320)] string Email,
    [property: Required, MinLength(1), MaxLength(120)] string DisplayName,
    [property: Required, MinLength(PasswordPolicy.MinimumNewLength), MaxLength(PasswordPolicy.MaximumLength)] string Password);

public sealed record LoginRequest(
    [property: Required, EmailAddress, MaxLength(320)] string Email,
    [property: Required, MinLength(1), MaxLength(PasswordPolicy.MaximumLength)] string Password);

public sealed record PasswordRecoveryRequest(
    [property: Required, EmailAddress, MaxLength(320)] string Email);

public sealed record PasswordRecoveryConfirmationRequest(
    [property: Required, EmailAddress, MaxLength(320)] string Email,
    [property: Required, RegularExpression("^[0-9]{6}$")] string Code,
    [property: Required, MinLength(PasswordPolicy.MinimumNewLength), MaxLength(PasswordPolicy.MaximumLength)] string NewPassword);

public sealed record ChangePasswordRequest(
    [property: Required, MinLength(1), MaxLength(PasswordPolicy.MaximumLength)] string CurrentPassword,
    [property: Required, MinLength(PasswordPolicy.MinimumNewLength), MaxLength(PasswordPolicy.MaximumLength)] string NewPassword);

public sealed record BootstrapStatusResponse(bool Available);

public sealed record CsrfTokenResponse(string Token);

public sealed record AuthenticatedUserResponse(Guid Id, string Email, string DisplayName, string Role, string? PreferredLanguage);

public sealed record PreferredLanguageRequest(
    [property: Required, RegularExpression("^(en|es-ES)$")] string PreferredLanguage);

public sealed record PasswordRecoveryRequestedResponse(string Message);
