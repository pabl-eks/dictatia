using System.Net;
using System.Security.Cryptography;
using System.Text;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Dictatia.Api.Identity.Application;

public sealed class OtpService(
    DictatiaDbContext db,
    UserManager<ApplicationUser> userManager,
    InvitationCryptoService crypto,
    IEmailSender emailSender,
    AuthRateLimiter rateLimiter,
    IOptions<EmailVerificationOptions> verificationOptions,
    IOptions<PublicAppOptions> publicAppOptions,
    ILogger<OtpService> logger)
{
    private const string GenericMessage = "If the address has a valid invitation, a verification code has been sent.";

    public async Task<OtpRequestResult> RequestAsync(string email, string remoteIp, CancellationToken cancellationToken)
    {
        var normalizedEmail = userManager.NormalizeEmail(email.Trim())!;
        var settings = verificationOptions.Value;
        var rate = rateLimiter.TryConsume(
            "otp-request",
            remoteIp,
            normalizedEmail,
            ipLimit: settings.RequestIpLimit,
            identityLimit: settings.RequestEmailLimit);
        if (!rate.Allowed)
        {
            return OtpRequestResult.RateLimited(rate.RetryAfterSeconds);
        }

        var now = DateTime.UtcNow;
        Guid? challengeId = null;
        string? code = null;
        DateTime? expiresAt = null;
        string? preferredLanguage = null;

        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            await LockEmailAsync(normalizedEmail, cancellationToken);
            var invitation = await db.Invitations
                .Where(item => item.NormalizedEmail == normalizedEmail && item.RevokedAtUtc == null && item.ConsumedAtUtc == null && item.ClosedAtUtc == null)
                .OrderByDescending(item => item.CreatedAtUtc)
                .FirstOrDefaultAsync(cancellationToken);
            if (invitation is null || invitation.IsExpired(now) || await db.Users.AnyAsync(user => user.NormalizedEmail == normalizedEmail, cancellationToken))
            {
                if (invitation?.IsExpired(now) == true)
                {
                    invitation.CloseIfExpired(now);
                    await db.SaveChangesAsync(cancellationToken);
                }

                await transaction.CommitAsync(cancellationToken);
                return OtpRequestResult.Accepted;
            }

            preferredLanguage = invitation.PreferredLanguage;

            var latest = await db.OtpChallenges
                .Where(challenge => challenge.InvitationId == invitation.Id)
                .OrderByDescending(challenge => challenge.IssuedAtUtc)
                .FirstOrDefaultAsync(cancellationToken);
            if (latest is not null && now - latest.IssuedAtUtc < TimeSpan.FromSeconds(settings.MinimumRequestIntervalSeconds))
            {
                return OtpRequestResult.RateLimited((int)Math.Ceiling((latest.IssuedAtUtc.AddSeconds(settings.MinimumRequestIntervalSeconds) - now).TotalSeconds));
            }

            var activeChallenges = await db.OtpChallenges
                .Where(challenge => challenge.InvitationId == invitation.Id && challenge.SupersededAtUtc == null && challenge.ConsumedAtUtc == null)
                .ToListAsync(cancellationToken);
            foreach (var activeChallenge in activeChallenges)
            {
                activeChallenge.MarkSuperseded(now);
            }

            challengeId = Guid.NewGuid();
            code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
            var key = await crypto.GetOrCreateKeyAsync(cancellationToken);
            var digest = InvitationCryptoService.ComputeDigest(key, invitation.Id, challengeId.Value, code);
            expiresAt = now.AddMinutes(settings.CodeLifetimeMinutes);
            db.OtpChallenges.Add(new OtpChallenge(invitation.Id, digest, now, expiresAt.Value, challengeId.Value));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        try
        {
            await emailSender.SendAsync(BuildMessage(email.Trim(), code!, expiresAt!.Value, preferredLanguage), cancellationToken);
            await MarkSentAsync(challengeId!.Value, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (EmailDeliveryException exception)
        {
            await MarkDeliveryFailedAsync(challengeId!.Value, exception.FailureCode, cancellationToken);
            logger.LogWarning("Invitation OTP delivery failed for challenge {ChallengeId} with code {FailureCode}", challengeId, exception.FailureCode);
        }
        catch (Exception)
        {
            await MarkDeliveryFailedAsync(challengeId!.Value, "delivery_failed", cancellationToken);
            logger.LogWarning("Invitation OTP delivery failed for challenge {ChallengeId}", challengeId);
        }

        return OtpRequestResult.Accepted;
    }

    public async Task<RegistrationResult> RegisterAsync(
        string email,
        string code,
        string displayName,
        string password,
        string remoteIp,
        CancellationToken cancellationToken)
    {
        var normalizedEmail = userManager.NormalizeEmail(email.Trim())!;
        var rate = rateLimiter.TryConsume("otp-verify", remoteIp, normalizedEmail, ipLimit: 60, identityLimit: 20);
        if (!rate.Allowed)
        {
            return RegistrationResult.RateLimited(rate.RetryAfterSeconds);
        }

        var now = DateTime.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockEmailAsync(normalizedEmail, cancellationToken);
        var invitation = await db.Invitations
            .Where(item => item.NormalizedEmail == normalizedEmail)
            .OrderByDescending(item => item.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);
        if (invitation is null || !invitation.IsOpen(now))
        {
            if (invitation?.IsExpired(now) == true)
            {
                invitation.CloseIfExpired(now);
                await db.SaveChangesAsync(cancellationToken);
            }

            return RegistrationResult.Invalid;
        }

        var challenge = await db.OtpChallenges
            .Where(item => item.InvitationId == invitation.Id && item.SupersededAtUtc == null && item.ConsumedAtUtc == null)
            .OrderByDescending(item => item.IssuedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);
        if (challenge is null || challenge.SentAtUtc is null)
        {
            return RegistrationResult.Invalid;
        }

        var key = await crypto.GetOrCreateKeyAsync(cancellationToken);
        var expected = InvitationCryptoService.ComputeDigest(key, invitation.Id, challenge.Id, code);
        if (!InvitationCryptoService.Matches(challenge.Digest, expected))
        {
            if (challenge.RegisterFailedAttempt(now, verificationOptions.Value.MaxAttempts))
            {
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }

            return RegistrationResult.Invalid;
        }

        if (!challenge.IsUsable(now, verificationOptions.Value.MaxAttempts))
        {
            return RegistrationResult.Invalid;
        }

        if (await db.Users.AnyAsync(user => user.NormalizedEmail == normalizedEmail, cancellationToken))
        {
            return RegistrationResult.Invalid;
        }

        var user = new ApplicationUser
        {
            UserName = email.Trim(),
            Email = email.Trim(),
            DisplayName = displayName.Trim(),
            EmailConfirmed = true,
            CreatedAtUtc = now,
            PreferredLanguage = invitation.PreferredLanguage
        };
        var createResult = await userManager.CreateAsync(user, password);
        if (!createResult.Succeeded)
        {
            return RegistrationResult.Invalid;
        }

        db.Memberships.Add(new Membership(Instance.SingletonId, user.Id, WorkspaceRole.MEMBER, now));
        challenge.Consume(now, verificationOptions.Value.MaxAttempts);
        invitation.Consume(now);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return RegistrationResult.Created(user);
    }

    private async Task MarkSentAsync(Guid challengeId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT \"Id\" FROM dictatia.\"OtpChallenges\" WHERE \"Id\" = {challengeId} FOR UPDATE", cancellationToken);
        var challenge = await db.OtpChallenges.SingleOrDefaultAsync(item => item.Id == challengeId, cancellationToken);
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
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT \"Id\" FROM dictatia.\"OtpChallenges\" WHERE \"Id\" = {challengeId} FOR UPDATE", cancellationToken);
        var challenge = await db.OtpChallenges.SingleOrDefaultAsync(item => item.Id == challengeId, cancellationToken);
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
        var publicAppUrl = publicAppOptions.Value.PublicAppUrl;
        var safeUrl = WebUtility.HtmlEncode(publicAppUrl);
        var expiresText = IdentityEmailText.FormatUtcDateTime(expiresAtUtc, language);
        var text = IdentityEmailText.Get("OtpText", language, code, publicAppUrl, expiresText);
        var html = IdentityEmailText.Get("OtpHtml", language, WebUtility.HtmlEncode(code), safeUrl, WebUtility.HtmlEncode(expiresText));
        return new EmailMessage(recipient, IdentityEmailText.Get("OtpSubject", language), text, html);
    }
}

public sealed record OtpRequestResult(OtpRequestResultKind Kind, int RetryAfterSeconds = 0)
{
    public static OtpRequestResult Accepted { get; } = new(OtpRequestResultKind.Accepted);
    public static OtpRequestResult RateLimited(int seconds) => new(OtpRequestResultKind.RateLimited, Math.Max(1, seconds));
}

public enum OtpRequestResultKind
{
    Accepted,
    RateLimited
}

public sealed record RegistrationResult(RegistrationResultKind Kind, ApplicationUser? User, int RetryAfterSeconds = 0)
{
    public static RegistrationResult Invalid { get; } = new(RegistrationResultKind.Invalid, null);
    public static RegistrationResult Created(ApplicationUser user) => new(RegistrationResultKind.Created, user);
    public static RegistrationResult RateLimited(int seconds) => new(RegistrationResultKind.RateLimited, null, Math.Max(1, seconds));
}

public enum RegistrationResultKind
{
    Invalid,
    Created,
    RateLimited
}
