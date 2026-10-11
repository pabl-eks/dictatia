namespace Dictatia.Api.Identity.Domain;

/// <summary>
/// One independently managed API credential belonging to an integration.
/// The recoverable secret is intentionally never a domain property.
/// </summary>
public sealed class IntegrationCredential
{
    public const int MinimumLifetimeDays = 1;
    public const int MaximumLifetimeDays = 1_825;
    public const int DefaultLifetimeDays = 365;

    public const string ActiveStatus = "ACTIVE";
    public const string ExpiredStatus = "EXPIRED";
    public const string RevokedStatus = "REVOKED";

    public const string IntegrationCreationOperation = "integration.create";
    public const string CredentialCreationOperation = "credential.create";

    private IntegrationCredential()
    {
    }

    public IntegrationCredential(
        Guid integrationId,
        string name,
        string keyId,
        byte[] secretHash,
        IEnumerable<string> permissions,
        DateTime createdAtUtc,
        int expiresInDays,
        Guid? createdByUserId,
        string creationIdempotencyKey,
        string creationRequestFingerprint,
        Guid? id = null,
        string? creationOperation = null)
    {
        if (integrationId == Guid.Empty)
        {
            throw new ArgumentException("An integration id is required.", nameof(integrationId));
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("A credential name is required.", nameof(name));
        }

        if (string.IsNullOrWhiteSpace(keyId))
        {
            throw new ArgumentException("A public key identifier is required.", nameof(keyId));
        }

        if (secretHash is null || secretHash.Length != 32)
        {
            throw new ArgumentException("A 32-byte credential hash is required.", nameof(secretHash));
        }

        if (expiresInDays is < MinimumLifetimeDays or > MaximumLifetimeDays)
        {
            throw new ArgumentOutOfRangeException(
                nameof(expiresInDays),
                expiresInDays,
                $"Credential lifetime must be between {MinimumLifetimeDays} and {MaximumLifetimeDays} days.");
        }

        if (string.IsNullOrWhiteSpace(creationIdempotencyKey))
        {
            throw new ArgumentException("An idempotency key is required.", nameof(creationIdempotencyKey));
        }

        if (string.IsNullOrWhiteSpace(creationRequestFingerprint))
        {
            throw new ArgumentException("A request fingerprint is required.", nameof(creationRequestFingerprint));
        }

        creationOperation ??= CredentialCreationOperation;
        if (creationOperation is not IntegrationCreationOperation and not CredentialCreationOperation)
        {
            throw new ArgumentException("An approved credential creation operation is required.", nameof(creationOperation));
        }

        var normalizedPermissions = (permissions ?? throw new ArgumentNullException(nameof(permissions)))
            .Where(permission => !string.IsNullOrWhiteSpace(permission))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (normalizedPermissions.Length == 0)
        {
            throw new ArgumentException("At least one permission is required.", nameof(permissions));
        }

        Id = id ?? Guid.NewGuid();
        IntegrationId = integrationId;
        Name = name;
        KeyId = keyId;
        SecretHash = (byte[])secretHash.Clone();
        Permissions = normalizedPermissions;
        CreatedAtUtc = DateTime.SpecifyKind(createdAtUtc, DateTimeKind.Utc);
        ExpiresAtUtc = CreatedAtUtc.AddDays(expiresInDays);
        CreatedByUserId = createdByUserId;
        CreationIdempotencyKey = creationIdempotencyKey;
        CreationRequestFingerprint = creationRequestFingerprint;
        CreationOperation = creationOperation;
    }

    public Guid Id { get; private set; }
    public Guid IntegrationId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string KeyId { get; private set; } = string.Empty;
    public byte[] SecretHash { get; private set; } = [];
    public string[] Permissions { get; private set; } = [];
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
    public Guid? CreatedByUserId { get; private set; }
    public DateTime? RevokedAtUtc { get; private set; }
    public Guid? RevokedByUserId { get; private set; }
    public string CreationIdempotencyKey { get; private set; } = string.Empty;
    public string CreationRequestFingerprint { get; private set; } = string.Empty;
    public string CreationOperation { get; private set; } = string.Empty;
    public Guid ConcurrencyToken { get; private set; } = Guid.NewGuid();

    public string GetStatus(DateTime nowUtc)
    {
        if (RevokedAtUtc is not null)
        {
            return RevokedStatus;
        }

        return ExpiresAtUtc <= DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc)
            ? ExpiredStatus
            : ActiveStatus;
    }

    public bool IsUsable(DateTime nowUtc, bool integrationIsActive) =>
        integrationIsActive && GetStatus(nowUtc) == ActiveStatus;

    /// <summary>
    /// Revocation is idempotent. Repeating it is a successful no-op.
    /// </summary>
    public bool Revoke(DateTime nowUtc, Guid? revokedByUserId)
    {
        if (RevokedAtUtc is not null)
        {
            return false;
        }

        RevokedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        RevokedByUserId = revokedByUserId;
        ConcurrencyToken = Guid.NewGuid();
        return true;
    }
}
