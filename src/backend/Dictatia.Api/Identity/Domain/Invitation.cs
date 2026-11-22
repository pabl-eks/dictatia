namespace Dictatia.Api.Identity.Domain;

public sealed class Invitation
{
    private Invitation()
    {
    }

    public Invitation(
        string emailAddress,
        string normalizedEmail,
        Guid createdByUserId,
        DateTime createdAtUtc,
        DateTime expiresAtUtc,
        string idempotencyKey,
        string requestFingerprint,
        string? preferredLanguage = null)
    {
        Id = Guid.NewGuid();
        EmailAddress = emailAddress;
        NormalizedEmail = normalizedEmail;
        CreatedByUserId = createdByUserId;
        CreatedAtUtc = DateTime.SpecifyKind(createdAtUtc, DateTimeKind.Utc);
        ExpiresAtUtc = DateTime.SpecifyKind(expiresAtUtc, DateTimeKind.Utc);
        IdempotencyKey = idempotencyKey;
        RequestFingerprint = requestFingerprint;
        PreferredLanguage = SupportedLanguage.IsSupported(preferredLanguage) ? preferredLanguage : null;
    }

    public Guid Id { get; private set; }
    public string EmailAddress { get; private set; } = string.Empty;
    public string NormalizedEmail { get; private set; } = string.Empty;
    public Guid CreatedByUserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
    public DateTime? RevokedAtUtc { get; private set; }
    public DateTime? ConsumedAtUtc { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }
    public DateTime? InvitationEmailLastAttemptAtUtc { get; private set; }
    public DateTime? InvitationEmailSentAtUtc { get; private set; }
    public DateTime? InvitationEmailDeliveryFailedAtUtc { get; private set; }
    public string? InvitationEmailFailureCode { get; private set; }
    public string? InvitationEmailIdempotencyKey { get; private set; }
    public string IdempotencyKey { get; private set; } = string.Empty;
    public string RequestFingerprint { get; private set; } = string.Empty;
    public string? PreferredLanguage { get; private set; }
    public Guid ConcurrencyToken { get; private set; } = Guid.NewGuid();

    public bool IsOpen(DateTime nowUtc) =>
        RevokedAtUtc is null &&
        ConsumedAtUtc is null &&
        ClosedAtUtc is null &&
        ExpiresAtUtc > nowUtc;

    public bool IsExpired(DateTime nowUtc) => ExpiresAtUtc <= nowUtc;

    public void CloseIfExpired(DateTime nowUtc)
    {
        if (IsExpired(nowUtc) && ClosedAtUtc is null)
        {
            ClosedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
            ConcurrencyToken = Guid.NewGuid();
        }
    }

    public void Revoke(DateTime nowUtc)
    {
        if (ConsumedAtUtc is not null)
        {
            throw new InvalidOperationException("A consumed invitation cannot be revoked.");
        }

        RevokedAtUtc ??= DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        ConcurrencyToken = Guid.NewGuid();
    }

    public void Consume(DateTime nowUtc)
    {
        if (!IsOpen(nowUtc))
        {
            throw new InvalidOperationException("Only an open invitation can be consumed.");
        }

        ConsumedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        ConcurrencyToken = Guid.NewGuid();
    }

    public void BeginInvitationEmailAttempt(DateTime nowUtc, string? idempotencyKey)
    {
        InvitationEmailLastAttemptAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        InvitationEmailSentAtUtc = null;
        InvitationEmailDeliveryFailedAtUtc = null;
        InvitationEmailFailureCode = null;
        InvitationEmailIdempotencyKey = idempotencyKey;
        ConcurrencyToken = Guid.NewGuid();
    }

    public void MarkInvitationEmailSent(DateTime nowUtc)
    {
        InvitationEmailSentAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        InvitationEmailDeliveryFailedAtUtc = null;
        InvitationEmailFailureCode = null;
        ConcurrencyToken = Guid.NewGuid();
    }

    public void MarkInvitationEmailDeliveryFailed(DateTime nowUtc, string failureCode)
    {
        InvitationEmailSentAtUtc = null;
        InvitationEmailDeliveryFailedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        InvitationEmailFailureCode = failureCode[..Math.Min(failureCode.Length, 64)];
        ConcurrencyToken = Guid.NewGuid();
    }

    public string? GetInvitationEmailDeliveryStatus()
    {
        if (InvitationEmailLastAttemptAtUtc is null)
        {
            return null;
        }

        return InvitationEmailSentAtUtc is not null
            ? "SENT"
            : InvitationEmailDeliveryFailedAtUtc is not null
                ? "FAILED"
                : "PENDING";
    }
}
