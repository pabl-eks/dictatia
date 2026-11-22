using System.Net;
using System.Security.Cryptography;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Dictatia.Api.Identity.Application;

public sealed class PasswordRecoveryService(
    DictatiaDbContext db,
    UserManager<ApplicationUser> userManager,
    InvitationCryptoService crypto,
    IEmailSender emailSender,
    AuthRateLimiter rateLimiter,
    ActiveMembershipService memberships,
    IOptions<PasswordRecoveryOptions> options,
    IOptions<PublicAppOptions> publicAppOptions,
    ILogger<PasswordRecoveryService> logger)
{
    private const string GenericMessage = "If the address is eligible, recovery instructions have been sent.";

    public async Task<PasswordRecoveryRequestResult> RequestAsync(
        string email,
        string remoteIp,
        CancellationToken cancellationToken)
    {
        var normalizedEmail = userManager.NormalizeEmail(email.Trim())!;
        var settings = options.Value;
        var rate = rateLimiter.TryConsume(
            "password-recovery-request",
            remoteIp,
            normalizedEmail,
            settings.RequestIpLimit,
            settings.RequestEmailLimit);
        if (!rate.Allowed)
        {
            return PasswordRecoveryRequestResult.RateLimited(rate.RetryAfterSeconds);
        }

        var now = DateTime.UtcNow;
        Guid? challengeId = null;
        string? code = null;
        DateTime? expiresAt = null;
        string? recipient = null;
        string? preferredLanguage = null;

        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            await LockEmailAsync(normalizedEmail, cancellationToken);

            var latest = await db.PasswordRecoveryChallenges
                .Where(challenge => challenge.NormalizedEmail == normalizedEmail)
                .OrderByDescending(challenge => challenge.IssuedAtUtc)
                .FirstOrDefaultAsync(cancellationToken);
            if (latest is not null && now - latest.IssuedAtUtc < TimeSpan.FromSeconds(settings.MinimumRequestIntervalSeconds))
            {
                return PasswordRecoveryRequestResult.RateLimited(
                    (int)Math.Ceiling((latest.IssuedAtUtc.AddSeconds(settings.MinimumRequestIntervalSeconds) - now).TotalSeconds));
            }

            var instance = await db.Instances.SingleAsync(cancellationToken);
            var user = await db.Users.SingleOrDefaultAsync(
                candidate => candidate.NormalizedEmail == normalizedEmail,
                cancellationToken);
            var membership = user is null
                ? null
                : await memberships.GetForUserAsync(user.Id, cancellationToken);

            if (!instance.IsInitialized || user is null || membership is null || string.IsNullOrWhiteSpace(user.Email))
            {
                await transaction.CommitAsync(cancellationToken);
                return PasswordRecoveryRequestResult.Accepted;
            }

            var activeChallenges = await db.PasswordRecoveryChallenges
                .Where(challenge => challenge.NormalizedEmail == normalizedEmail &&
                                    challenge.SupersededAtUtc == null &&
                                    challenge.ConsumedAtUtc == null)
                .ToListAsync(cancellationToken);
            foreach (var activeChallenge in activeChallenges)
            {
                activeChallenge.MarkSuperseded(now);
            }

            challengeId = Guid.NewGuid();
            code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
            var key = await crypto.GetOrCreateKeyAsync(cancellationToken);
            var digest = InvitationCryptoService.ComputeRecoveryDigest(key, user.Id, challengeId.Value, code);
            expiresAt = now.AddMinutes(settings.CodeLifetimeMinutes);
            db.PasswordRecoveryChallenges.Add(new PasswordRecoveryChallenge(
                user.Id,
                normalizedEmail,
                digest,
                now,
                expiresAt.Value,
                challengeId.Value));
            recipient = user.Email;
            preferredLanguage = user.PreferredLanguage;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        try
        {
            await emailSender.SendAsync(BuildMessage(recipient!, code!, expiresAt!.Value, preferredLanguage), cancellationToken);
            await MarkSentAsync(challengeId!.Value, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (EmailDeliveryException exception)
        {
            await MarkDeliveryFailedAsync(challengeId!.Value, exception.FailureCode, cancellationToken);
            logger.LogWarning("Password recovery delivery failed for challenge {ChallengeId} with code {FailureCode}", challengeId, exception.FailureCode);
        }
        catch (Exception)
        {
            await MarkDeliveryFailedAsync(challengeId!.Value, "delivery_failed", cancellationToken);
            logger.LogWarning("Password recovery delivery failed for challenge {ChallengeId}", challengeId);
        }

        return PasswordRecoveryRequestResult.Accepted;
    }

    public async Task<PasswordRecoveryConfirmationResult> ConfirmAsync(
        string email,
        string code,
        string newPassword,
        string remoteIp,
        CancellationToken cancellationToken)
    {
        var normalizedEmail = userManager.NormalizeEmail(email.Trim())!;
        var settings = options.Value;
        var rate = rateLimiter.TryConsume(
            "password-recovery-confirm",
            remoteIp,
            normalizedEmail,
            settings.ConfirmationIpLimit,
            settings.ConfirmationEmailLimit);
        if (!rate.Allowed)
        {
            return PasswordRecoveryConfirmationResult.RateLimited(rate.RetryAfterSeconds);
        }

        var now = DateTime.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockEmailAsync(normalizedEmail, cancellationToken);

        var challenge = await db.PasswordRecoveryChallenges
            .Where(item => item.NormalizedEmail == normalizedEmail &&
                           item.SupersededAtUtc == null &&
                           item.ConsumedAtUtc == null)
            .OrderByDescending(item => item.IssuedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);
        if (challenge is null)
        {
            return PasswordRecoveryConfirmationResult.Invalid;
        }

        var user = await userManager.FindByIdAsync(challenge.UserId.ToString());
        var membership = user is null ? null : await memberships.GetForUserAsync(user.Id, cancellationToken);
        if (user is null || membership is null)
        {
            return PasswordRecoveryConfirmationResult.Invalid;
        }

        var key = await crypto.GetOrCreateKeyAsync(cancellationToken);
        var expected = InvitationCryptoService.ComputeRecoveryDigest(key, user.Id, challenge.Id, code);
        if (!challenge.IsUsable(now, settings.MaxAttempts) ||
            !InvitationCryptoService.Matches(challenge.Digest, expected))
        {
            if (challenge.RegisterFailedAttempt(now, settings.MaxAttempts))
            {
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }

            return PasswordRecoveryConfirmationResult.Invalid;
        }

        var removeResult = await userManager.RemovePasswordAsync(user);
        if (!removeResult.Succeeded)
        {
            return PasswordRecoveryConfirmationResult.Invalid;
        }

        var addResult = await userManager.AddPasswordAsync(user, newPassword);
        if (!addResult.Succeeded)
        {
            return PasswordRecoveryConfirmationResult.Invalid;
        }

        var stampResult = await userManager.UpdateSecurityStampAsync(user);
        if (!stampResult.Succeeded)
        {
            return PasswordRecoveryConfirmationResult.Invalid;
        }

        challenge.Consume(now, settings.MaxAttempts);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return PasswordRecoveryConfirmationResult.Success;
    }

    public async Task<PasswordChangeResult> ChangePasswordAsync(
        Guid userId,
        string currentPassword,
        string newPassword,
        string remoteIp,
        CancellationToken cancellationToken)
    {
        var user = await userManager.FindByIdAsync(userId.ToString());
        var normalizedEmail = user?.NormalizedEmail;
        var settings = options.Value;
        var rate = rateLimiter.TryConsume(
            "password-change",
            remoteIp,
            normalizedEmail,
            settings.ConfirmationIpLimit,
            settings.ConfirmationEmailLimit);
        if (!rate.Allowed)
        {
            return PasswordChangeResult.RateLimited(rate.RetryAfterSeconds);
        }

        if (user is null || string.IsNullOrWhiteSpace(normalizedEmail))
        {
            return PasswordChangeResult.Invalid;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockEmailAsync(normalizedEmail, cancellationToken);
        var membership = await memberships.GetForUserAsync(user.Id, cancellationToken);
        if (membership is null)
        {
            return PasswordChangeResult.Invalid;
        }

        var changeResult = await userManager.ChangePasswordAsync(user, currentPassword, newPassword);
        if (!changeResult.Succeeded)
        {
            return PasswordChangeResult.Invalid;
        }

        var stampResult = await userManager.UpdateSecurityStampAsync(user);
        if (!stampResult.Succeeded)
        {
            return PasswordChangeResult.Invalid;
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return PasswordChangeResult.Success;
    }

    private async Task MarkSentAsync(Guid challengeId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT \"Id\" FROM dictatia.\"PasswordRecoveryChallenges\" WHERE \"Id\" = {challengeId} FOR UPDATE",
            cancellationToken);
        var challenge = await db.PasswordRecoveryChallenges.SingleOrDefaultAsync(item => item.Id == challengeId, cancellationToken);
        challenge?.MarkSent(DateTime.UtcNow);
        if (challenge is not null)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    private async Task MarkDeliveryFailedAsync(Guid challengeId, string failureCode, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT \"Id\" FROM dictatia.\"PasswordRecoveryChallenges\" WHERE \"Id\" = {challengeId} FOR UPDATE",
            cancellationToken);
        var challenge = await db.PasswordRecoveryChallenges.SingleOrDefaultAsync(item => item.Id == challengeId, cancellationToken);
        challenge?.MarkDeliveryFailed(DateTime.UtcNow, failureCode[..Math.Min(failureCode.Length, 64)]);
        if (challenge is not null)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    private async Task LockEmailAsync(string normalizedEmail, CancellationToken cancellationToken)
    {
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({normalizedEmail}, 0))",
            cancellationToken);
    }

    private EmailMessage BuildMessage(string recipient, string code, DateTime expiresAtUtc, string? preferredLanguage)
    {
        var language = SupportedLanguage.OrEnglish(preferredLanguage);
        var expiresText = IdentityEmailText.FormatUtcDateTime(expiresAtUtc, language);
        var publicAppUrl = publicAppOptions.Value.PublicAppUrl;
        var text = IdentityEmailText.Get("RecoveryText", language, code, publicAppUrl, expiresText);
        var html = IdentityEmailText.Get("RecoveryHtml", language, WebUtility.HtmlEncode(code), WebUtility.HtmlEncode(publicAppUrl), WebUtility.HtmlEncode(expiresText));
        return new EmailMessage(recipient, IdentityEmailText.Get("RecoverySubject", language), text, html);
    }
}

public sealed record PasswordRecoveryRequestResult(PasswordRecoveryRequestResultKind Kind, int RetryAfterSeconds = 0)
{
    public static PasswordRecoveryRequestResult Accepted { get; } = new(PasswordRecoveryRequestResultKind.Accepted);
    public static PasswordRecoveryRequestResult RateLimited(int seconds) => new(PasswordRecoveryRequestResultKind.RateLimited, Math.Max(1, seconds));
}

public enum PasswordRecoveryRequestResultKind
{
    Accepted,
    RateLimited
}

public sealed record PasswordRecoveryConfirmationResult(PasswordRecoveryConfirmationResultKind Kind, int RetryAfterSeconds = 0)
{
    public static PasswordRecoveryConfirmationResult Success { get; } = new(PasswordRecoveryConfirmationResultKind.Success);
    public static PasswordRecoveryConfirmationResult Invalid { get; } = new(PasswordRecoveryConfirmationResultKind.Invalid);
    public static PasswordRecoveryConfirmationResult RateLimited(int seconds) => new(PasswordRecoveryConfirmationResultKind.RateLimited, Math.Max(1, seconds));
}

public enum PasswordRecoveryConfirmationResultKind
{
    Success,
    Invalid,
    RateLimited
}

public sealed record PasswordChangeResult(PasswordChangeResultKind Kind, int RetryAfterSeconds = 0)
{
    public static PasswordChangeResult Success { get; } = new(PasswordChangeResultKind.Success);
    public static PasswordChangeResult Invalid { get; } = new(PasswordChangeResultKind.Invalid);
    public static PasswordChangeResult RateLimited(int seconds) => new(PasswordChangeResultKind.RateLimited, Math.Max(1, seconds));
}

public enum PasswordChangeResultKind
{
    Success,
    Invalid,
    RateLimited
}
