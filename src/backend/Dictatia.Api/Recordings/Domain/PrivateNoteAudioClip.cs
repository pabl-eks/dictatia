namespace Dictatia.Api.Recordings.Domain;

public sealed class PrivateNoteAudioClip
{
    private PrivateNoteAudioClip() { }

    public PrivateNoteAudioClip(
        Guid privateNoteId,
        string originalFileName,
        string contentType,
        long byteLength,
        double durationSeconds,
        string storageKey,
        DateTime createdAtUtc,
        Guid? id = null,
        DateTimeOffset? recordedAtUtc = null,
        DateTimeOffset? importedFileModifiedAtUtc = null)
    {
        if (privateNoteId == Guid.Empty) throw new ArgumentException("A note reference is required.", nameof(privateNoteId));
        if (string.IsNullOrWhiteSpace(originalFileName) || originalFileName.Length > 255 || originalFileName.Contains('/') || originalFileName.Contains('\\'))
            throw new ArgumentException("The original file name must contain between one and 255 characters.", nameof(originalFileName));
        if (string.IsNullOrWhiteSpace(contentType) || contentType.Length > 100)
            throw new ArgumentException("The content type must contain between one and 100 characters.", nameof(contentType));
        if (byteLength <= 0) throw new ArgumentOutOfRangeException(nameof(byteLength));
        if (double.IsNaN(durationSeconds) || double.IsInfinity(durationSeconds) || durationSeconds < 0 || durationSeconds > 600)
            throw new ArgumentOutOfRangeException(nameof(durationSeconds));
        if (string.IsNullOrWhiteSpace(storageKey) || storageKey.Length > 200 || storageKey.Contains('/') || storageKey.Contains('\\'))
            throw new ArgumentException("The storage key must be an opaque file name.", nameof(storageKey));

        Id = id ?? Guid.NewGuid();
        PrivateNoteId = privateNoteId;
        OriginalFileName = originalFileName;
        ContentType = contentType;
        ByteLength = byteLength;
        DurationSeconds = durationSeconds;
        StorageKey = storageKey;
        CreatedAtUtc = DateTime.SpecifyKind(createdAtUtc, DateTimeKind.Utc);
        RecordedAtUtc = AcceptRecordedAt(recordedAtUtc, CreatedAtUtc, DurationSeconds);
        ImportedFileModifiedAtUtc = AcceptImportedFileModifiedAt(importedFileModifiedAtUtc);
    }

    public Guid Id { get; private set; }
    public Guid PrivateNoteId { get; private set; }
    public string OriginalFileName { get; private set; } = null!;
    public string ContentType { get; private set; } = null!;
    public long ByteLength { get; private set; }
    public double DurationSeconds { get; private set; }
    public string StorageKey { get; private set; } = null!;
    public DateTime CreatedAtUtc { get; private set; }
    public DateTimeOffset? RecordedAtUtc { get; private set; }
    public DateTimeOffset? ImportedFileModifiedAtUtc { get; private set; }

    private static DateTimeOffset? AcceptRecordedAt(
        DateTimeOffset? claim,
        DateTime createdAtUtc,
        double durationSeconds)
    {
        if (claim is null) return null;

        var created = new DateTimeOffset(DateTime.SpecifyKind(createdAtUtc, DateTimeKind.Utc));
        var recorded = claim.Value.ToUniversalTime();
        var age = created - recorded;
        return recorded <= created.AddMinutes(2) && age <= TimeSpan.FromSeconds(durationSeconds + 15 * 60)
            ? recorded
            : null;
    }

    private static DateTimeOffset? AcceptImportedFileModifiedAt(DateTimeOffset? value)
    {
        if (value is null) return null;
        var utc = value.Value.ToUniversalTime();
        return utc > DateTimeOffset.UnixEpoch && utc <= DateTimeOffset.UtcNow.AddDays(1) ? utc : null;
    }
}
