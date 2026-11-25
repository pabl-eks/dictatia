using System.Security.Cryptography;
using System.Text;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Dictatia.Api.Identity.Application;

public sealed class InvitationService(
    DictatiaDbContext db,
    UserManager<ApplicationUser> userManager,
    IOptions<InvitationOptions> invitationOptions,
    IOptions<EmailVerificationOptions> verificationOptions,
    AuthRateLimiter rateLimiter)
{
    public async Task<InvitationCommandResult> CreateAsync(
        Guid adminUserId,
        string email,
        string? preferredLanguage,
        string idempotencyKey,
        string remoteIp,
        CancellationToken cancellationToken)
    {
        var emailAddress = email.Trim();
        var normalizedEmail = userManager.NormalizeEmail(emailAddress)!;
        var fingerprintPayload = preferredLanguage is null ? normalizedEmail : $"{normalizedEmail}\n{preferredLanguage}";
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprintPayload)));

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockEmailAsync(normalizedEmail, cancellationToken);

        var previousByKey = await db.Invitations.SingleOrDefaultAsync(
            invitation => invitation.CreatedByUserId == adminUserId && invitation.IdempotencyKey == idempotencyKey,
            cancellationToken);
        if (previousByKey is not null)
        {
            return previousByKey.RequestFingerprint == fingerprint
                ? InvitationCommandResult.Created(previousByKey, isNew: false)
                : InvitationCommandResult.Conflict;
        }

        var rate = rateLimiter.TryConsume(
            "invitation-create",
            remoteIp,
            adminUserId.ToString("N"),
            ipLimit: 100,
            identityLimit: 30);
        if (!rate.Allowed)
        {
            return InvitationCommandResult.RateLimited(rate.RetryAfterSeconds);
        }

        if (await db.Users.AnyAsync(user => user.NormalizedEmail == normalizedEmail, cancellationToken))
        {
            return InvitationCommandResult.ExistingUser;
        }

        var existing = await db.Invitations
            .Where(invitation => invitation.NormalizedEmail == normalizedEmail &&
                                 invitation.RevokedAtUtc == null &&
                                 invitation.ConsumedAtUtc == null &&
                                 invitation.ClosedAtUtc == null)
            .OrderByDescending(invitation => invitation.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);
        var now = DateTime.UtcNow;
        if (existing is not null)
        {
            existing.CloseIfExpired(now);
            if (!existing.IsOpen(now))
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            else
            {
                return InvitationCommandResult.Conflict;
            }
        }

        var invitation = new Invitation(
            emailAddress,
            normalizedEmail,
            adminUserId,
            now,
            now.AddDays(invitationOptions.Value.LifetimeDays),
            idempotencyKey,
            fingerprint,
            preferredLanguage ?? await db.Users
                .Where(user => user.Id == adminUserId)
                .Select(user => user.PreferredLanguage)
                .SingleOrDefaultAsync(cancellationToken));
        db.Invitations.Add(invitation);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return InvitationCommandResult.Created(invitation, isNew: true);
    }

    public async Task<InvitationListResponseModel> ListAsync(int page, int pageSize, CancellationToken cancellationToken)
    {
        var query = db.Invitations.AsNoTracking().OrderByDescending(invitation => invitation.CreatedAtUtc).ThenByDescending(invitation => invitation.Id);
        var total = await query.CountAsync(cancellationToken);
        var invitations = await query.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        var ids = invitations.Select(invitation => invitation.Id).ToArray();
        var challenges = await db.OtpChallenges.AsNoTracking()
            .Where(challenge => ids.Contains(challenge.InvitationId))
            .GroupBy(challenge => challenge.InvitationId)
            .Select(group => group.OrderByDescending(challenge => challenge.IssuedAtUtc).First())
            .ToDictionaryAsync(challenge => challenge.InvitationId, cancellationToken);

        var now = DateTime.UtcNow;
        return new InvitationListResponseModel(
            invitations.Select(invitation => InvitationSummaryModel.From(invitation, challenges.GetValueOrDefault(invitation.Id), now, verificationOptions.Value.MaxAttempts)).ToArray(),
            page,
            pageSize,
            total);
    }

    public async Task<InvitationCommandResult> RevokeAsync(Guid invitationId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT \"Id\" FROM dictatia.\"Invitations\" WHERE \"Id\" = {invitationId} FOR UPDATE", cancellationToken);
        var invitation = await db.Invitations.SingleOrDefaultAsync(item => item.Id == invitationId, cancellationToken);
        if (invitation is null)
        {
            return InvitationCommandResult.NotFound;
        }

        if (invitation.ConsumedAtUtc is not null)
        {
            return InvitationCommandResult.Conflict;
        }

        invitation.Revoke(DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return InvitationCommandResult.Revoked;
    }

    public async Task<Invitation?> FindOpenAsync(string normalizedEmail, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var invitation = await db.Invitations
            .Where(item => item.NormalizedEmail == normalizedEmail && item.RevokedAtUtc == null && item.ConsumedAtUtc == null && item.ClosedAtUtc == null)
            .OrderByDescending(item => item.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);
        if (invitation is not null && invitation.IsExpired(nowUtc))
        {
            invitation.CloseIfExpired(nowUtc);
            await db.SaveChangesAsync(cancellationToken);
            return null;
        }

        return invitation;
    }

    private async Task LockEmailAsync(string normalizedEmail, CancellationToken cancellationToken)
    {
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({normalizedEmail}, 0))",
            cancellationToken);
    }
}

public sealed record InvitationCommandResult(InvitationCommandKind Kind, Invitation? Invitation, int RetryAfterSeconds = 0, bool IsNew = false)
{
    public static InvitationCommandResult Created(Invitation invitation, bool isNew) => new(InvitationCommandKind.Created, invitation, IsNew: isNew);
    public static InvitationCommandResult Conflict { get; } = new(InvitationCommandKind.Conflict, null);
    public static InvitationCommandResult ExistingUser { get; } = new(InvitationCommandKind.ExistingUser, null);
    public static InvitationCommandResult NotFound { get; } = new(InvitationCommandKind.NotFound, null);
    public static InvitationCommandResult Revoked { get; } = new(InvitationCommandKind.Revoked, null);
    public static InvitationCommandResult RateLimited(int seconds) => new(InvitationCommandKind.RateLimited, null, Math.Max(1, seconds));
}

public enum InvitationCommandKind
{
    Created,
    Conflict,
    ExistingUser,
    NotFound,
    Revoked,
    RateLimited
}

public sealed record InvitationListResponseModel(
    IReadOnlyCollection<InvitationSummaryModel> Items,
    int Page,
    int PageSize,
    int TotalCount);

public sealed record InvitationSummaryModel(
    Guid Id,
    string Email,
    string PreferredLanguage,
    string Status,
    DateTime CreatedAtUtc,
    DateTime ExpiresAtUtc,
    DateTime? LastOtpAttemptAtUtc,
    string? LastOtpDeliveryStatus,
    DateTime? LastInvitationEmailAttemptAtUtc,
    string? LastInvitationEmailDeliveryStatus)
{
    public static InvitationSummaryModel From(Invitation invitation, OtpChallenge? challenge, DateTime nowUtc, int maxAttempts)
    {
        var status = invitation.ConsumedAtUtc is not null
            ? "CONSUMED"
            : invitation.RevokedAtUtc is not null
                ? "REVOKED"
                : invitation.IsExpired(nowUtc) || invitation.ClosedAtUtc is not null
                    ? "EXPIRED"
                    : "PENDING";
        var challengeStatus = challenge is null
            ? null
            : challenge.ConsumedAtUtc is not null
                ? "CONSUMED"
                : challenge.SupersededAtUtc is not null
                    ? "SUPERSEDED"
                    : challenge.DeliveryFailedAtUtc is not null
                        ? "FAILED"
                        : challenge.IsExpired(nowUtc)
                            ? "EXPIRED"
                            : challenge.FailedAttemptCount >= maxAttempts
                                ? "EXHAUSTED"
                                : challenge.SentAtUtc is not null ? "SENT" : "PENDING";
        return new(
            invitation.Id,
            invitation.EmailAddress,
            SupportedLanguage.OrEnglish(invitation.PreferredLanguage),
            status,
            invitation.CreatedAtUtc,
            invitation.ExpiresAtUtc,
            challenge?.LastAttemptAtUtc,
            challengeStatus,
            invitation.InvitationEmailLastAttemptAtUtc,
            invitation.GetInvitationEmailDeliveryStatus());
    }
}
