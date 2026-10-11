using System.Net;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Dictatia.Api.Identity.Application;

public sealed class InvitationEmailNotificationService(
    DictatiaDbContext db,
    IEmailSender emailSender,
    AuthRateLimiter rateLimiter,
    IOptions<PublicAppOptions> publicAppOptions,
    ILogger<InvitationEmailNotificationService> logger)
{
    private static readonly TimeSpan SmtpTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan StalePendingThreshold = TimeSpan.FromSeconds(60);

    public async Task<InvitationEmailDeliveryModel?> SendInitialAsync(
        Guid invitationId,
        CancellationToken cancellationToken)
    {
        var attempt = await BeginInitialAttemptAsync(invitationId, cancellationToken);
        return attempt is null
            ? null
            : await ExecuteAttemptAsync(attempt, cancellationToken);
    }

    public async Task<InvitationEmailResendResult> ResendAsync(
        Guid invitationId,
        Guid adminUserId,
        string idempotencyKey,
        string remoteIp,
        CancellationToken cancellationToken)
    {
        var attempt = await BeginResendAttemptAsync(
            invitationId,
            adminUserId,
            idempotencyKey,
            remoteIp,
            cancellationToken);
        if (attempt.Kind != InvitationEmailResendKind.Started)
        {
            return attempt.Result is null
                ? new InvitationEmailResendResult(attempt.Kind, null, attempt.RetryAfterSeconds)
                : InvitationEmailResendResult.Completed(attempt.Result);
        }

        var delivery = await ExecuteAttemptAsync(attempt.Attempt!, cancellationToken);
        return InvitationEmailResendResult.Completed(delivery!);
    }

    private async Task<InvitationEmailAttempt?> BeginInitialAttemptAsync(
        Guid invitationId,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var invitation = await LoadForUpdateAsync(invitationId, cancellationToken);
        if (invitation is null)
        {
            await transaction.CommitAsync(cancellationToken);
            return null;
        }

        invitation.BeginInvitationEmailAttempt(DateTime.UtcNow, idempotencyKey: null);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return CreateAttempt(invitation);
    }

    private async Task<InvitationEmailResendStart> BeginResendAttemptAsync(
        Guid invitationId,
        Guid adminUserId,
        string idempotencyKey,
        string remoteIp,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var invitation = await LoadForUpdateAsync(invitationId, cancellationToken);
        if (invitation is null)
        {
            return InvitationEmailResendStart.NotFound;
        }

        var currentDelivery = InvitationEmailDeliveryModel.From(invitation);
        if (string.Equals(invitation.InvitationEmailIdempotencyKey, idempotencyKey, StringComparison.Ordinal))
        {
            await transaction.CommitAsync(cancellationToken);
            return InvitationEmailResendStart.Replay(currentDelivery);
        }

        var now = DateTime.UtcNow;
        if (currentDelivery.Status == "SENT")
        {
            return InvitationEmailResendStart.Conflict;
        }

        if (!invitation.IsOpen(now))
        {
            return InvitationEmailResendStart.Unavailable;
        }

        if (currentDelivery.Status is not ("FAILED" or "PENDING"))
        {
            return InvitationEmailResendStart.Unavailable;
        }

        if (currentDelivery.Status == "PENDING" &&
            invitation.InvitationEmailLastAttemptAtUtc > now - StalePendingThreshold)
        {
            return InvitationEmailResendStart.Unavailable;
        }

        var rate = rateLimiter.TryConsume(
            "invitation-resend",
            remoteIp,
            adminUserId.ToString("N"),
            ipLimit: 20,
            identityLimit: 5);
        if (!rate.Allowed)
        {
            return InvitationEmailResendStart.RateLimited(rate.RetryAfterSeconds);
        }

        invitation.BeginInvitationEmailAttempt(now, idempotencyKey);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return InvitationEmailResendStart.Started(CreateAttempt(invitation));
    }

    private async Task<InvitationEmailDeliveryModel?> ExecuteAttemptAsync(
        InvitationEmailAttempt attempt,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(SmtpTimeout);

        try
        {
            await emailSender.SendAsync(attempt.Message, timeout.Token);
            return await CompleteAttemptAsync(attempt, success: true, failureCode: null, cancellationToken);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return await CompleteAttemptAsync(attempt, success: false, failureCode: "smtp_timeout", cancellationToken);
        }
        catch (EmailDeliveryException exception)
        {
            var failureCode = ToSafeFailureCode(exception.FailureCode);
            logger.LogWarning(
                "Invitation email delivery failed for invitation {InvitationId} with code {FailureCode}",
                attempt.InvitationId,
                failureCode);
            return await CompleteAttemptAsync(attempt, success: false, failureCode, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            logger.LogWarning("Invitation email delivery failed for invitation {InvitationId}", attempt.InvitationId);
            return await CompleteAttemptAsync(attempt, success: false, "smtp_delivery_failed", cancellationToken);
        }
    }

    private async Task<InvitationEmailDeliveryModel?> CompleteAttemptAsync(
        InvitationEmailAttempt attempt,
        bool success,
        string? failureCode,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var invitation = await LoadForUpdateAsync(attempt.InvitationId, cancellationToken);
        if (invitation is null)
        {
            await transaction.CommitAsync(cancellationToken);
            return null;
        }

        if (invitation.ConcurrencyToken != attempt.ConcurrencyToken)
        {
            logger.LogDebug("Ignoring stale invitation email result for invitation {InvitationId}", attempt.InvitationId);
            await transaction.CommitAsync(cancellationToken);
            return InvitationEmailDeliveryModel.From(invitation);
        }

        var now = DateTime.UtcNow;
        if (success)
        {
            invitation.MarkInvitationEmailSent(now);
        }
        else
        {
            invitation.MarkInvitationEmailDeliveryFailed(now, ToSafeFailureCode(failureCode));
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return InvitationEmailDeliveryModel.From(invitation);
    }

    private async Task<Invitation?> LoadForUpdateAsync(Guid invitationId, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT \"Id\" FROM dictatia.\"Invitations\" WHERE \"Id\" = {invitationId} FOR UPDATE",
            cancellationToken);
        return await db.Invitations.SingleOrDefaultAsync(item => item.Id == invitationId, cancellationToken);
    }

    private InvitationEmailAttempt CreateAttempt(Invitation invitation) =>
        new(
            invitation.Id,
            invitation.ConcurrencyToken,
            BuildMessage(invitation.EmailAddress, invitation.ExpiresAtUtc));

    private EmailMessage BuildMessage(string recipient, DateTime expiresAtUtc)
    {
        var invitationRegistrationUrl = BuildInvitationRegistrationUrl(
            publicAppOptions.Value.PublicAppUrl,
            recipient);
        var safeUrl = PlainText(invitationRegistrationUrl);
        var expiresText = expiresAtUtc.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'");
        var text = $"You have been invited to join Dictatia. Open {safeUrl} and request a verification code through the Complete registration by invitation form. The invitation expires at {expiresText}. If you did not expect this invitation, you can ignore this message.";
        var html = $"<p>You have been invited to join Dictatia.</p><p><a href=\"{WebUtility.HtmlEncode(invitationRegistrationUrl)}\">Complete registration by invitation</a> and request a verification code.</p><p>The invitation expires at {WebUtility.HtmlEncode(expiresText)}. If you did not expect this invitation, you can ignore this message.</p>";
        return new EmailMessage(recipient, "You have been invited to join Dictatia", text, html);
    }

    private static string BuildInvitationRegistrationUrl(string publicAppUrl, string recipient)
    {
        var builder = new UriBuilder(publicAppUrl)
        {
            Fragment = $"email={Uri.EscapeDataString(recipient)}"
        };
        var existingQuery = builder.Query.TrimStart('?');
        builder.Query = string.IsNullOrEmpty(existingQuery)
            ? "flow=invitation-registration"
            : $"{existingQuery}&flow=invitation-registration";
        return builder.Uri.AbsoluteUri;
    }

    private static string PlainText(string value) => value.Replace('\r', ' ').Replace('\n', ' ');

    private static string ToSafeFailureCode(string? failureCode) => failureCode switch
    {
        "smtp_not_configured" => "smtp_not_configured",
        "smtp_timeout" => "smtp_timeout",
        "smtp_delivery_failed" => "smtp_delivery_failed",
        _ => "smtp_delivery_failed"
    };

}

public sealed record InvitationEmailDeliveryModel(
    Guid InvitationId,
    DateTime? LastAttemptAtUtc,
    string? Status)
{
    public static InvitationEmailDeliveryModel From(Invitation invitation) =>
        new(invitation.Id, invitation.InvitationEmailLastAttemptAtUtc, invitation.GetInvitationEmailDeliveryStatus());
}

public sealed record InvitationEmailResendResult(
    InvitationEmailResendKind Kind,
    InvitationEmailDeliveryModel? Delivery,
    int RetryAfterSeconds = 0)
{
    public static InvitationEmailResendResult Completed(InvitationEmailDeliveryModel delivery) =>
        new(InvitationEmailResendKind.Completed, delivery);
}

public enum InvitationEmailResendKind
{
    Completed,
    Started,
    NotFound,
    Conflict,
    Unavailable,
    RateLimited
}

internal sealed record InvitationEmailResendStart(
    InvitationEmailResendKind Kind,
    InvitationEmailAttempt? Attempt,
    InvitationEmailDeliveryModel? Result,
    int RetryAfterSeconds = 0)
{
    public static InvitationEmailResendStart NotFound { get; } = new(InvitationEmailResendKind.NotFound, null, null);
    public static InvitationEmailResendStart Conflict { get; } = new(InvitationEmailResendKind.Conflict, null, null);
    public static InvitationEmailResendStart Unavailable { get; } = new(InvitationEmailResendKind.Unavailable, null, null);
    public static InvitationEmailResendStart RateLimited(int seconds) => new(InvitationEmailResendKind.RateLimited, null, null, Math.Max(1, seconds));
    public static InvitationEmailResendStart Replay(InvitationEmailDeliveryModel result) => new(InvitationEmailResendKind.Completed, null, result);
    public static InvitationEmailResendStart Started(InvitationEmailAttempt attempt) => new(InvitationEmailResendKind.Started, attempt, null);
}

internal sealed record InvitationEmailAttempt(Guid InvitationId, Guid ConcurrencyToken, EmailMessage Message);
