namespace Dictatia.Api.Recordings.Domain;

public sealed class PrivateNote
{
    private PrivateNote() { }

    public PrivateNote(Guid ownerUserId, string? text, Guid? customerId, DateTime nowUtc, Guid? id = null)
    {
        Id = id ?? Guid.NewGuid();
        OwnerUserId = ownerUserId;
        CustomerId = customerId;
        Text = text is null ? null : NormalizeText(text);
        CreatedAtUtc = UpdatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        ConcurrencyToken = Guid.NewGuid();
    }

    public Guid Id { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public Guid? CustomerId { get; private set; }
    public string? Text { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }
    public Guid ConcurrencyToken { get; private set; }
    public string? AudioContentType { get; private set; }
    public long? AudioByteLength { get; private set; }
    public double? AudioDurationSeconds { get; private set; }
    public string? AudioStorageKey { get; private set; }

    public bool HasAudio => AudioStorageKey is not null;

    public void UpdateText(string? text, DateTime nowUtc)
    {
        Update(text, CustomerId, nowUtc);
    }

    public void Update(string? text, Guid? customerId, DateTime nowUtc)
    {
        _ = ApplyUpdate(text, customerId, nowUtc, removeAudio: false);
    }

    public string? UpdateAndDetachAudio(string? text, Guid? customerId, DateTime nowUtc) =>
        ApplyUpdate(text, customerId, nowUtc, removeAudio: true);

    public void AttachAudio(string contentType, long byteLength, double durationSeconds, string storageKey, DateTime nowUtc)
    {
        AudioContentType = contentType;
        AudioByteLength = byteLength;
        AudioDurationSeconds = durationSeconds;
        AudioStorageKey = storageKey;
        UpdatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        ConcurrencyToken = Guid.NewGuid();
    }

    public string? DetachAudio(DateTime nowUtc)
    {
        return ApplyUpdate(Text, CustomerId, nowUtc, removeAudio: true);
    }

    private string? ApplyUpdate(string? text, Guid? customerId, DateTime nowUtc, bool removeAudio)
    {
        var key = removeAudio ? AudioStorageKey : null;
        Text = text is null ? null : NormalizeText(text);
        CustomerId = customerId;
        if (removeAudio)
        {
            AudioContentType = null;
            AudioByteLength = null;
            AudioDurationSeconds = null;
            AudioStorageKey = null;
        }
        UpdatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        ConcurrencyToken = Guid.NewGuid();
        return key;
    }

    public static string NormalizeText(string value) => value.Trim();
}
