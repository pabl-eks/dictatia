using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Dictatia.Api.Identity.Application;

public sealed class AuthenticationService(
    DictatiaDbContext db,
    UserManager<ApplicationUser> userManager,
    SignInManager<ApplicationUser> signInManager,
    ActiveMembershipService memberships,
    IOptions<IdentityOptions> identityOptions)
{
    public async Task<LoginResult> LoginAsync(string email, string password, CancellationToken cancellationToken)
    {
        var normalizedEmail = userManager.NormalizeEmail(email.Trim());
        var user = await db.Users.SingleOrDefaultAsync(
            candidate => candidate.NormalizedEmail == normalizedEmail,
            cancellationToken);

        if (user is null)
        {
            return LoginResult.Failed;
        }

        var membership = await memberships.GetForUserAsync(user.Id, cancellationToken);
        if (membership is null)
        {
            return LoginResult.Failed;
        }

        var passwordValid = await userManager.CheckPasswordAsync(user, password);
        if (!passwordValid)
        {
            return LoginResult.Failed;
        }

        await signInManager.SignInAsync(user, isPersistent: false);
        return LoginResult.Success;
    }

    public async Task<AuthenticatedIdentity?> GetActiveIdentityAsync(ClaimsPrincipal? principal, CancellationToken cancellationToken)
    {
        if (!ActiveMembershipService.TryGetUserId(principal ?? new ClaimsPrincipal(), out var userId))
        {
            return null;
        }

        var membership = await memberships.GetForUserAsync(userId, cancellationToken);
        if (membership is null)
        {
            return null;
        }

        var user = await userManager.FindByIdAsync(userId.ToString());
        if (user is null || string.IsNullOrWhiteSpace(user.Email))
        {
            return null;
        }

        var securityStampClaim = principal?.FindFirstValue(identityOptions.Value.ClaimsIdentity.SecurityStampClaimType);
        if (string.IsNullOrWhiteSpace(securityStampClaim) ||
            string.IsNullOrWhiteSpace(user.SecurityStamp) ||
            !CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(securityStampClaim),
                Encoding.UTF8.GetBytes(user.SecurityStamp)))
        {
            return null;
        }

        return string.IsNullOrWhiteSpace(user.Email)
            ? null
            : new AuthenticatedIdentity(user, membership.Role);
    }

    public async Task<Guid?> GetActiveUserIdAsync(ClaimsPrincipal? principal, CancellationToken cancellationToken) =>
        (await GetActiveIdentityAsync(principal, cancellationToken))?.User.Id;

    public async Task<ActiveActor?> GetActiveActorAsync(ClaimsPrincipal? principal, CancellationToken cancellationToken) =>
        await GetActiveIdentityAsync(principal, cancellationToken) is { } identity
            ? new ActiveActor(identity.User.Id, identity.Role) : null;

    public async Task<bool> UpdatePreferredLanguageAsync(ApplicationUser user, string language)
    {
        if (!SupportedLanguage.IsSupported(language))
        {
            return false;
        }

        user.PreferredLanguage = language;
        var result = await userManager.UpdateAsync(user);
        return result.Succeeded;
    }
}

public sealed record ActiveActor(Guid UserId, WorkspaceRole Role);

public sealed record AuthenticatedIdentity(ApplicationUser User, WorkspaceRole Role);

public readonly record struct LoginResult(bool Succeeded)
{
    public static LoginResult Success => new(true);
    public static LoginResult Failed => new(false);
}
