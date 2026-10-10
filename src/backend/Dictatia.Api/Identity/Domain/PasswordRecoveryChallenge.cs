namespace Dictatia.Api.Identity.Domain;

public sealed class PasswordRecoveryChallenge
{
    private PasswordRecoveryChallenge()
    {
    }

    public PasswordRecoveryChallenge(
        Guid userId,
        string normalizedEmail,
        byte[] digest,
        DateTime issuedAtUtc,
        DateTime expiresAtUtc,
        Guid? id = null)
    {
        Id = id ?? Guid.NewGuid();
        UserId = userId;
        NormalizedEmail = normalizedEmail;
        Digest = digest;
        IssuedAtUtc = DateTime.SpecifyKind(issuedAtUtc, DateTimeKind.Utc);
        ExpiresAtUtc = DateTime.SpecifyKind(expiresAtUtc, DateTimeKind.Utc);
    }

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public string NormalizedEmail { get; private set; } = string.Empty;
    public byte[] Digest { get; private set; } = [];
    public DateTime IssuedAtUtc { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
    public int FailedAttemptCount { get; private set; }
    public DateTime? LastAttemptAtUtc { get; private set; }
    public DateTime? SentAtUtc { get; private set; }
    public DateTime? DeliveryFailedAtUtc { get; private set; }
    public string? DeliveryFailureCode { get; private set; }
    public DateTime? SupersededAtUtc { get; private set; }
    public DateTime? ConsumedAtUtc { get; private set; }
    public Guid ConcurrencyToken { get; private set; } = Guid.NewGuid();

    public bool IsExpired(DateTime nowUtc) => ExpiresAtUtc <= nowUtc;

    public bool IsUsable(DateTime nowUtc, int maxAttempts) =>
        SentAtUtc is not null &&
        DeliveryFailedAtUtc is null &&
        SupersededAtUtc is null &&
        ConsumedAtUtc is null &&
        FailedAttemptCount < maxAttempts &&
        !IsExpired(nowUtc);

    public void MarkSuperseded(DateTime nowUtc)
    {
        SupersededAtUtc ??= DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        ConcurrencyToken = Guid.NewGuid();
    }

    public void MarkSent(DateTime nowUtc)
    {
        if (SupersededAtUtc is not null || ConsumedAtUtc is not null)
        {
            return;
        }

        SentAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        DeliveryFailedAtUtc = null;
        DeliveryFailureCode = null;
        ConcurrencyToken = Guid.NewGuid();
    }

    public void MarkDeliveryFailed(DateTime nowUtc, string failureCode)
    {
        if (SupersededAtUtc is not null || ConsumedAtUtc is not null)
        {
            return;
        }

        DeliveryFailedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        DeliveryFailureCode = failureCode;
        ConcurrencyToken = Guid.NewGuid();
    }

    public bool RegisterFailedAttempt(DateTime nowUtc, int maxAttempts)
    {
        if (!IsUsable(nowUtc, maxAttempts))
        {
            return false;
        }

        FailedAttemptCount++;
        LastAttemptAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        ConcurrencyToken = Guid.NewGuid();
        return true;
    }

    public void Consume(DateTime nowUtc, int maxAttempts)
    {
        if (!IsUsable(nowUtc, maxAttempts))
        {
            throw new InvalidOperationException("Only a usable password recovery challenge can be consumed.");
        }

        ConsumedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        ConcurrencyToken = Guid.NewGuid();
    }
}
