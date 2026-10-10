using System.ComponentModel.DataAnnotations;

namespace Dictatia.Api.Identity.Api;

public sealed record BootstrapRequest(
    [property: Required, EmailAddress, MaxLength(320)] string Email,
    [property: Required, MinLength(1), MaxLength(120)] string DisplayName,
    [property: Required, MinLength(12), MaxLength(128)] string Password);

public sealed record LoginRequest(
    [property: Required, EmailAddress, MaxLength(320)] string Email,
    [property: Required, MinLength(1), MaxLength(128)] string Password);

public sealed record BootstrapStatusResponse(bool Available);

public sealed record CsrfTokenResponse(string Token);

public sealed record AuthenticatedUserResponse(Guid Id, string Email, string DisplayName, string Role);
