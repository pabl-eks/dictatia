namespace Dictatia.Api.Identity.Domain;

public sealed class Instance
{
    public static readonly Guid SingletonId = Guid.Parse("00000000-0000-0000-0000-000000000001");

    public Guid Id { get; private set; } = SingletonId;
    public DateTime? InitializedAtUtc { get; private set; }
    public DateTime CreatedAtUtc { get; private set; } = DateTime.UtcNow;
    public string? OtpHmacKeyCiphertext { get; private set; }

    public bool IsInitialized => InitializedAtUtc is not null;

    public void MarkInitialized(DateTime nowUtc)
    {
        if (IsInitialized)
        {
            throw new InvalidOperationException("The instance is already initialized.");
        }

        InitializedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
    }

    public void SetOtpHmacKeyCiphertext(string ciphertext)
    {
        if (string.IsNullOrWhiteSpace(ciphertext))
        {
            throw new ArgumentException("A protected HMAC key is required.", nameof(ciphertext));
        }

        OtpHmacKeyCiphertext ??= ciphertext;
    }
}
