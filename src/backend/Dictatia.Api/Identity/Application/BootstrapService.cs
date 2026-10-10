using System.Data;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Dictatia.Api.Identity.Application;

public sealed class BootstrapService(
    DictatiaDbContext db,
    UserManager<ApplicationUser> userManager,
    ILogger<BootstrapService> logger)
{
    private const long BootstrapLockKey = 5_831_721;

    public async Task<BootstrapResult> BootstrapAsync(
        string email,
        string displayName,
        string password,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        await db.Database.ExecuteSqlRawAsync($"SELECT pg_advisory_xact_lock({BootstrapLockKey})", cancellationToken);

        var instance = await db.Instances.SingleAsync(cancellationToken);
        if (instance.IsInitialized)
        {
            return BootstrapResult.AlreadyInitialized;
        }

        var user = new ApplicationUser
        {
            UserName = email.Trim(),
            Email = email.Trim(),
            DisplayName = displayName.Trim(),
            EmailConfirmed = true,
            CreatedAtUtc = DateTime.UtcNow
        };

        var createResult = await userManager.CreateAsync(user, password);
        if (!createResult.Succeeded)
        {
            return BootstrapResult.Invalid(createResult.Errors.Select(error => error.Code).ToArray());
        }

        db.Memberships.Add(new Membership(Instance.SingletonId, user.Id, WorkspaceRole.ADMIN, DateTime.UtcNow));
        instance.MarkInitialized(DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        logger.LogInformation("Dictatia instance initialized by user {UserId}", user.Id);
        return BootstrapResult.Created(user);
    }
}

public sealed record BootstrapResult(BootstrapResultKind Kind, ApplicationUser? User, IReadOnlyCollection<string> Errors)
{
    public static BootstrapResult AlreadyInitialized { get; } = new(BootstrapResultKind.AlreadyInitialized, null, []);
    public static BootstrapResult Created(ApplicationUser user) => new(BootstrapResultKind.Created, user, []);
    public static BootstrapResult Invalid(IReadOnlyCollection<string> errors) => new(BootstrapResultKind.Invalid, null, errors);
}

public enum BootstrapResultKind
{
    Created,
    AlreadyInitialized,
    Invalid
}
