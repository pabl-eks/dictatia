using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Dictatia.Api.Identity.Infrastructure.Security;

public static class IntegrationAuthenticationDefaults
{
    public const string AuthenticationScheme = "Dictatia.IntegrationBearer";
    public const string PolicyScheme = "Dictatia.Authentication";
    public const string AuthKindClaim = "dictatia:auth_kind";
    public const string IntegrationIdClaim = "dictatia:integration_id";
    public const string CredentialIdClaim = "dictatia:integration_credential_id";
    public const string CredentialKeyIdClaim = "dictatia:integration_key_id";
    public const string PermissionClaim = "dictatia:integration_permission";
    public const string IntegrationAuthKind = "integration";
}

public static class IntegrationPermissions
{
    public const string SelfRead = "integration.self.read";
    public const string CustomersRead = "customers.read";
    public const string CustomersWrite = "customers.write";
    public const string ContactsRead = "contacts.read";
    public const string ContactsWrite = "contacts.write";
    public const string ActivitiesRead = "activities.read";
    public const string ActivitiesWrite = "activities.write";
    public const string CommitmentsRead = "commitments.read";
    public const string CommitmentsWrite = "commitments.write";
    public const string PrivateNotesRead = "private-notes.read";
    public const string PrivateNotesWrite = "private-notes.write";
}

public static class IntegrationAuthorizationPolicies
{
    public const string SelfRead = "Dictatia.Integration.SelfRead";
}

/// <summary>
/// The policy selector must be used as the default authentication scheme by
/// the composition root. Any Authorization header, including an empty,
/// malformed or unknown scheme, is routed to the Bearer handler and cannot
/// fall through to the cookie handler.
/// </summary>
public static class IntegrationAuthenticationSchemeSelector
{
    public static string Select(HttpContext context) =>
        context.Request.Headers.ContainsKey("Authorization")
            ? IntegrationAuthenticationDefaults.AuthenticationScheme
            : IdentityConstants.ApplicationScheme;
}

/// <summary>
/// Application-side lookup boundary. Implementations must look up the public
/// key id, verify the purpose-separated hash, and reject expired, revoked or
/// integration-deactivated credentials before returning a result.
/// </summary>
public interface IIntegrationCredentialResolver
{
    Task<IntegrationCredentialAuthentication?> ResolveAsync(
        string keyId,
        ReadOnlyMemory<byte> secretBytes,
        CancellationToken cancellationToken);
}

public sealed record IntegrationCredentialAuthentication(
    Guid IntegrationId,
    Guid CredentialId,
    string KeyId,
    IReadOnlyCollection<string> Permissions);

public sealed class IntegrationBearerAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IIntegrationCredentialResolver credentials,
    AuthRateLimiter rateLimiter)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    private const string RateLimitOperation = "integration-api";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("Authorization", out var authorizationValues))
        {
            return AuthenticateResult.NoResult();
        }

        var remoteIp = Context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var ipDecision = rateLimiter.TryConsumeIntegrationIp(RateLimitOperation, remoteIp);
        if (!ipDecision.Allowed)
        {
            SetRateLimitedResponse(ipDecision);
            return AuthenticateResult.Fail("rate_limited");
        }

        if (authorizationValues.Count != 1 ||
            !AuthenticationHeaderValue.TryParse(authorizationValues[0], out var authorization) ||
            !string.Equals(authorization.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(authorization.Parameter) ||
            authorization.Parameter.IndexOfAny([' ', '\t', '\r', '\n', ',']) >= 0)
        {
            return AuthenticateResult.Fail("invalid_bearer");
        }

        var secretService = Context.RequestServices.GetRequiredService<IIntegrationCredentialSecretService>();
        if (!secretService.TryParse(authorization.Parameter, out var parsedToken))
        {
            return AuthenticateResult.Fail("invalid_bearer");
        }

        IntegrationCredentialAuthentication? credential;
        try
        {
            credential = await credentials.ResolveAsync(
                parsedToken.KeyId,
                parsedToken.SecretBytes,
                Context.RequestAborted);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(parsedToken.SecretBytes);
        }

        if (credential is null)
        {
            return AuthenticateResult.Fail("invalid_bearer");
        }

        var credentialDecision = rateLimiter.TryConsumeIntegrationCredential(
            RateLimitOperation,
            credential.KeyId);
        if (!credentialDecision.Allowed)
        {
            SetRateLimitedResponse(credentialDecision);
            return AuthenticateResult.Fail("rate_limited");
        }

        var claims = new List<Claim>
        {
            new(IntegrationAuthenticationDefaults.AuthKindClaim, IntegrationAuthenticationDefaults.IntegrationAuthKind),
            new(IntegrationAuthenticationDefaults.IntegrationIdClaim, credential.IntegrationId.ToString("D")),
            new(IntegrationAuthenticationDefaults.CredentialIdClaim, credential.CredentialId.ToString("D")),
            new(IntegrationAuthenticationDefaults.CredentialKeyIdClaim, credential.KeyId)
        };
        claims.AddRange(credential.Permissions.Select(permission =>
            new Claim(IntegrationAuthenticationDefaults.PermissionClaim, permission)));

        var identity = new ClaimsIdentity(claims, IntegrationAuthenticationDefaults.AuthenticationScheme);
        return AuthenticateResult.Success(new AuthenticationTicket(
            new ClaimsPrincipal(identity),
            IntegrationAuthenticationDefaults.AuthenticationScheme));
    }

    private void SetRateLimitedResponse(RateLimitDecision decision)
    {
        Response.StatusCode = StatusCodes.Status429TooManyRequests;
        Response.Headers.RetryAfter = decision.RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        // Preserve the rate-limit decision instead of allowing the default
        // challenge implementation to turn it into a 401 response.
        if (Response.StatusCode == StatusCodes.Status429TooManyRequests)
        {
            await ProblemDetailsResponse.WriteAsync(Context, StatusCodes.Status429TooManyRequests, "Too Many Requests", "rate_limited");
            return;
        }

        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "Bearer";
        await ProblemDetailsResponse.WriteAsync(Context, StatusCodes.Status401Unauthorized, "Unauthorized", "unauthorized");
    }

    protected override async Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        await ProblemDetailsResponse.WriteAsync(Context, StatusCodes.Status403Forbidden, "Forbidden", "forbidden");
    }
}

public sealed record IntegrationPermissionRequirement(string Permission) : IAuthorizationRequirement;

public sealed class IntegrationPermissionAuthorizationHandler
    : AuthorizationHandler<IntegrationPermissionRequirement>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        IntegrationPermissionRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated == true &&
            context.User.HasClaim(
                IntegrationAuthenticationDefaults.AuthKindClaim,
                IntegrationAuthenticationDefaults.IntegrationAuthKind) &&
            context.User.HasClaim(IntegrationAuthenticationDefaults.PermissionClaim, requirement.Permission))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}

public static class IntegrationClaimsPrincipalExtensions
{
    public static bool IsIntegrationPrincipal(this ClaimsPrincipal principal) =>
        principal.HasClaim(
            IntegrationAuthenticationDefaults.AuthKindClaim,
            IntegrationAuthenticationDefaults.IntegrationAuthKind);

    public static bool HasIntegrationPermission(this ClaimsPrincipal principal, string permission) =>
        principal.IsIntegrationPrincipal() &&
        principal.HasClaim(IntegrationAuthenticationDefaults.PermissionClaim, permission);

    public static bool TryGetIntegrationId(this ClaimsPrincipal principal, out Guid integrationId) =>
        Guid.TryParse(
            principal.FindFirstValue(IntegrationAuthenticationDefaults.IntegrationIdClaim),
            out integrationId);

    public static bool TryGetCredentialId(this ClaimsPrincipal principal, out Guid credentialId) =>
        Guid.TryParse(
            principal.FindFirstValue(IntegrationAuthenticationDefaults.CredentialIdClaim),
            out credentialId);
}
