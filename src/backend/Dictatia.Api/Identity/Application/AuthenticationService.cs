using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Dictatia.Api.Identity.Application;

public sealed class AuthenticationService(
    DictatiaDbContext db,
    UserManager<ApplicationUser> userManager,
    SignInManager<ApplicationUser> signInManager,
    ActiveMembershipService memberships)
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

    public async Task<AuthenticatedIdentity?> GetActiveIdentityAsync(Guid userId, CancellationToken cancellationToken)
    {
        var membership = await memberships.GetForUserAsync(userId, cancellationToken);
        if (membership is null)
        {
            return null;
        }

        var user = await userManager.FindByIdAsync(userId.ToString());
        return user is null || string.IsNullOrWhiteSpace(user.Email)
            ? null
            : new AuthenticatedIdentity(user, membership.Role);
    }
}

public sealed record AuthenticatedIdentity(ApplicationUser User, WorkspaceRole Role);

public readonly record struct LoginResult(bool Succeeded)
{
    public static LoginResult Success => new(true);
    public static LoginResult Failed => new(false);
}
