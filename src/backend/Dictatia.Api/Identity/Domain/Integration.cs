namespace Dictatia.Api.Identity.Domain;

/// <summary>
/// Technical identity for one external application or application environment.
/// It is deliberately independent from ASP.NET Identity users.
/// </summary>
public sealed class Integration
{
    private Integration()
    {
    }

    public Integration(
        string identifier,
        string name,
        Guid? createdByUserId,
        DateTime createdAtUtc,
        string creationIdempotencyKey,
        string creationRequestFingerprint,
        Guid? id = null)
    {
        if (string.IsNullOrWhiteSpace(identifier))
        {
            throw new ArgumentException("An integration identifier is required.", nameof(identifier));
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("An integration name is required.", nameof(name));
        }

        if (string.IsNullOrWhiteSpace(creationIdempotencyKey))
        {
            throw new ArgumentException("An idempotency key is required.", nameof(creationIdempotencyKey));
        }

        if (string.IsNullOrWhiteSpace(creationRequestFingerprint))
        {
            throw new ArgumentException("A request fingerprint is required.", nameof(creationRequestFingerprint));
        }

        Id = id ?? Guid.NewGuid();
        Identifier = identifier;
        Name = name;
        CreatedByUserId = createdByUserId;
        CreatedAtUtc = DateTime.SpecifyKind(createdAtUtc, DateTimeKind.Utc);
        CreationIdempotencyKey = creationIdempotencyKey;
        CreationRequestFingerprint = creationRequestFingerprint;
    }

    public const string ActiveStatus = "ACTIVE";
    public const string DeactivatedStatus = "DEACTIVATED";

    public Guid Id { get; private set; }
    public string Identifier { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public Guid? CreatedByUserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? DeactivatedAtUtc { get; private set; }
    public Guid? DeactivatedByUserId { get; private set; }
    public string CreationIdempotencyKey { get; private set; } = string.Empty;
    public string CreationRequestFingerprint { get; private set; } = string.Empty;
    public Guid ConcurrencyToken { get; private set; } = Guid.NewGuid();

    public bool IsActive => DeactivatedAtUtc is null;

    public string GetStatus() => IsActive ? ActiveStatus : DeactivatedStatus;

    /// <summary>
    /// Deactivation is terminal in MVP-004. Repeating it is a successful no-op.
    /// </summary>
    public bool Deactivate(DateTime nowUtc, Guid? deactivatedByUserId)
    {
        if (DeactivatedAtUtc is not null)
        {
            return false;
        }

        DeactivatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        DeactivatedByUserId = deactivatedByUserId;
        ConcurrencyToken = Guid.NewGuid();
        return true;
    }
}
