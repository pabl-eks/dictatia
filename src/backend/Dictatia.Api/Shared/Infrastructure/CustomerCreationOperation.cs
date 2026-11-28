namespace Dictatia.Api.Shared.Infrastructure;

public sealed class CustomerCreationOperation
{
    private CustomerCreationOperation() { }

    public CustomerCreationOperation(string actorKind, Guid actorId, string operation, string key, string fingerprint,
        Guid? customerId, Guid? targetCustomerId, Guid? addressId, DateTime nowUtc)
    {
        Id = Guid.NewGuid();
        ActorKind = actorKind;
        ActorId = actorId;
        Operation = operation;
        IdempotencyKey = key;
        RequestFingerprint = fingerprint;
        CustomerId = customerId;
        TargetCustomerId = targetCustomerId;
        AddressId = addressId;
        CreatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        ExpiresAtUtc = CreatedAtUtc.AddDays(7);
    }

    public Guid Id { get; private set; }
    public string ActorKind { get; private set; } = string.Empty;
    public Guid ActorId { get; private set; }
    public string Operation { get; private set; } = string.Empty;
    public string IdempotencyKey { get; private set; } = string.Empty;
    public string RequestFingerprint { get; private set; } = string.Empty;
    public Guid? CustomerId { get; private set; }
    public Guid? TargetCustomerId { get; private set; }
    public Guid? AddressId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
}
